# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY ["services/Community/SCDC.Community.Grpc/SCDC.Community.Grpc.csproj", "services/Community/SCDC.Community.Grpc/"]
COPY ["services/Identity/SCDC.Identity.Grpc/SCDC.Identity.Grpc.csproj", "services/Identity/SCDC.Identity.Grpc/"]
COPY ["services/Messaging/SCDC.Messaging.Grpc/SCDC.Messaging.Grpc.csproj", "services/Messaging/SCDC.Messaging.Grpc/"]
COPY ["services/Messaging/SCDC.Messaging.Domain/SCDC.Messaging.Domain.csproj", "services/Messaging/SCDC.Messaging.Domain/"]
COPY ["services/Messaging/SCDC.Messaging.Application/SCDC.Messaging.Application.csproj", "services/Messaging/SCDC.Messaging.Application/"]
COPY ["services/Messaging/SCDC.Messaging.Infrastructure/SCDC.Messaging.Infrastructure.csproj", "services/Messaging/SCDC.Messaging.Infrastructure/"]
COPY ["services/Messaging/SCDC.Messaging.Api/SCDC.Messaging.Api.csproj", "services/Messaging/SCDC.Messaging.Api/"]
COPY ["services/SCDC.Contracts/SCDC.Contracts.csproj", "services/SCDC.Contracts/"]
COPY ["services/Shared/SCDC.Shared.Core/SCDC.Shared.Core.csproj", "services/Shared/SCDC.Shared.Core/"]
COPY docs/contracts/grpc/ docs/contracts/grpc/
COPY docs/fixtures/text-policy.json docs/fixtures/text-policy.json
RUN dotnet restore "services/Messaging/SCDC.Messaging.Api/SCDC.Messaging.Api.csproj"
COPY services/Messaging/ services/Messaging/
COPY services/SCDC.Contracts/ services/SCDC.Contracts/
COPY services/Shared/SCDC.Shared.Core/ services/Shared/SCDC.Shared.Core/
COPY services/Identity/SCDC.Identity.Grpc/ services/Identity/SCDC.Identity.Grpc/
COPY services/Community/SCDC.Community.Grpc/ services/Community/SCDC.Community.Grpc/
RUN dotnet publish "services/Messaging/SCDC.Messaging.Api/SCDC.Messaging.Api.csproj" -c Release --no-restore -o /app/publish /p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV DOTNET_EnableDiagnostics=0
EXPOSE 8080 8443
COPY --from=build /app/publish .
RUN mkdir -p /app/messaging-cursor-keys /app/messaging-keys /app/auth-public && chown -R "$APP_UID:$APP_UID" /app/messaging-cursor-keys /app/messaging-keys /app/auth-public && chmod 700 /app/messaging-cursor-keys /app/messaging-keys
USER $APP_UID
ENTRYPOINT ["dotnet", "SCDC.Messaging.Api.dll"]
