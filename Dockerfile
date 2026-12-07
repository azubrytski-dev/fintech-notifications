FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/Fintech.Notifications.Domain/ src/Fintech.Notifications.Domain/
COPY src/Fintech.Notifications.Application/ src/Fintech.Notifications.Application/
COPY src/Fintech.Notifications.Infrastructure/ src/Fintech.Notifications.Infrastructure/
COPY src/Fintech.Notifications.Api/ src/Fintech.Notifications.Api/
RUN dotnet restore src/Fintech.Notifications.Api
RUN dotnet publish src/Fintech.Notifications.Api -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Fintech.Notifications.Api.dll"]
