FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY WalkmanSync.Bridge.csproj .
RUN dotnet restore WalkmanSync.Bridge.csproj
COPY . .
RUN dotnet publish WalkmanSync.Bridge.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "WalkmanSync.Bridge.dll"]
