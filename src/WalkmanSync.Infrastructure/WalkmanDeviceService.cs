using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using WalkmanSync.Core;

namespace WalkmanSync.Infrastructure;

public sealed class WalkmanDeviceService : IWalkmanDeviceService
{
    public IReadOnlyList<WalkmanStorage> FindStorages()
    {
        var results = new List<WalkmanStorage>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is DriveType.CDRom or DriveType.Network or DriveType.Ram)
                {
                    continue;
                }

                var hasMusic = Directory.Exists(Path.Combine(drive.RootDirectory.FullName, "MUSIC"));
                var hasCfw = Directory.Exists(Path.Combine(drive.RootDirectory.FullName, "CFW"));
                var label = drive.VolumeLabel;
                var likely = hasCfw || hasMusic ||
                             label.Contains("WALKMAN", StringComparison.OrdinalIgnoreCase) ||
                             label.Contains("SONY", StringComparison.OrdinalIgnoreCase);
                if (drive.DriveType != DriveType.Removable && !likely)
                {
                    continue;
                }

                results.Add(new WalkmanStorage(
                    drive.Name.TrimEnd('\\'),
                    string.IsNullOrWhiteSpace(label) ? drive.Name : $"{label} ({drive.Name.TrimEnd('\\')})",
                    drive.RootDirectory.FullName,
                    drive.TotalSize,
                    drive.AvailableFreeSpace,
                    likely,
                    label.Contains("SD", StringComparison.OrdinalIgnoreCase)));
            }
            catch (IOException)
            {
                // A removable drive may disappear during enumeration.
            }
            catch (UnauthorizedAccessException)
            {
                // Do not require elevation for ordinary storage detection.
            }
        }

        return results
            .OrderByDescending(storage => storage.IsLikelyWalkman)
            .ThenBy(storage => storage.DisplayName)
            .ToArray();
    }

    public Task<DeviceIdentity> InspectAsync(
        WalkmanStorage storage,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SonyDnkInspector.Inspect(storage));
    }

    private static class SonyDnkInspector
    {
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint ShareRead = 0x00000001;
        private const uint ShareWrite = 0x00000002;
        private const uint OpenExisting = 3;
        private const uint IoctlScsiPassThrough = 0x0004D004;
        private const byte ScsiIoctlDataIn = 1;

        public static DeviceIdentity Inspect(WalkmanStorage storage)
        {
            var volumePath = $@"\\.\{storage.Id}";
            using var handle = CreateFile(
                volumePath,
                GenericRead | GenericWrite,
                ShareRead | ShareWrite,
                IntPtr.Zero,
                OpenExisting,
                0,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return BasicIdentity(storage, $"Read-only Sony identity query unavailable: {new Win32Exception().Message}");
            }

            try
            {
                var serial = ReadString(handle, 0x23, 1, 8);
                var product = ReadString(handle, 0x23, 6, 12);
                var modelId = ReadUInt32(handle, 0x23, 9);
                var destination = ReadUInt32(handle, 0x23, 8);
                var updateName = ReadString(handle, 0x23, 21, 8);
                return new DeviceIdentity(
                    ModelName(modelId, product),
                    serial,
                    product,
                    modelId,
                    destination,
                    updateName,
                    "Sony DNK read-only SCSI",
                    null);
            }
            catch (Exception exception)
            {
                return BasicIdentity(storage, $"Sony DNK query failed without changing the device: {exception.Message}");
            }
        }

        private static DeviceIdentity BasicIdentity(WalkmanStorage storage, string warning) =>
            new(
                storage.IsLikelyWalkman ? "Sony Walkman" : storage.DisplayName,
                null,
                null,
                null,
                null,
                null,
                "Windows volume information",
                warning);

        private static string ModelName(uint modelId, string? productId)
        {
            if (!string.IsNullOrWhiteSpace(productId))
            {
                return productId.Trim();
            }

            return modelId == 0x24000004
                ? "Sony Walkman NW-A40 series"
                : $"Sony Walkman model 0x{modelId:X8}";
        }

        private static string? ReadString(SafeFileHandle handle, byte command, byte subCommand, ushort size)
        {
            var bytes = ReadProperty(handle, command, subCommand, size);
            return Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' ', '\r', '\n');
        }

        private static uint ReadUInt32(SafeFileHandle handle, byte command, byte subCommand)
        {
            var bytes = ReadProperty(handle, command, subCommand, 4);
            return BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }

        private static byte[] ReadProperty(
            SafeFileHandle handle,
            byte command,
            byte subCommand,
            ushort size)
        {
            var headerSize = Marshal.SizeOf<ScsiPassThrough>();
            const int senseSize = 32;
            var totalSize = headerSize + size + senseSize;
            var pointer = Marshal.AllocHGlobal(totalSize);
            try
            {
                Span<byte> clear = new byte[totalSize];
                Marshal.Copy(clear.ToArray(), 0, pointer, totalSize);
                var cdb = new byte[16];
                cdb[0] = 0xDD;
                cdb[7] = 0xBC;
                cdb[8] = (byte)(size >> 8);
                cdb[9] = (byte)size;
                cdb[10] = command;
                cdb[11] = subCommand;
                var passThrough = new ScsiPassThrough
                {
                    Length = checked((ushort)headerSize),
                    CdbLength = 12,
                    SenseInfoLength = senseSize,
                    DataIn = ScsiIoctlDataIn,
                    DataTransferLength = size,
                    TimeOutValue = 5,
                    DataBufferOffset = (UIntPtr)(uint)headerSize,
                    SenseInfoOffset = (uint)(headerSize + size),
                    Cdb = cdb
                };
                Marshal.StructureToPtr(passThrough, pointer, false);
                if (!DeviceIoControl(
                        handle,
                        IoctlScsiPassThrough,
                        pointer,
                        totalSize,
                        pointer,
                        totalSize,
                        out _,
                        IntPtr.Zero))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                var result = Marshal.PtrToStructure<ScsiPassThrough>(pointer);
                if (result.ScsiStatus != 0)
                {
                    throw new IOException($"SCSI status 0x{result.ScsiStatus:X2}");
                }

                var outputLength = Math.Min(size, checked((ushort)result.DataTransferLength));
                var output = new byte[outputLength];
                Marshal.Copy(IntPtr.Add(pointer, headerSize), output, 0, output.Length);
                return output;
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ScsiPassThrough
        {
            public ushort Length;
            public byte ScsiStatus;
            public byte PathId;
            public byte TargetId;
            public byte Lun;
            public byte CdbLength;
            public byte SenseInfoLength;
            public byte DataIn;
            public uint DataTransferLength;
            public uint TimeOutValue;
            public UIntPtr DataBufferOffset;
            public uint SenseInfoOffset;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
            public byte[] Cdb;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle device,
            uint controlCode,
            IntPtr inputBuffer,
            int inputBufferSize,
            IntPtr outputBuffer,
            int outputBufferSize,
            out int bytesReturned,
            IntPtr overlapped);
    }
}
