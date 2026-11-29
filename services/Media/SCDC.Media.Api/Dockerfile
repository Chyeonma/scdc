# Build context: repository root. Only Media, public contracts and Shared.Core are copied.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY services/Media/ services/Media/
COPY services/Shared/SCDC.Shared.Core/ services/Shared/SCDC.Shared.Core/
COPY services/SCDC.Contracts/ services/SCDC.Contracts/
COPY services/Identity/SCDC.Identity.Grpc/ services/Identity/SCDC.Identity.Grpc/
COPY docs/contracts/grpc/ docs/contracts/grpc/
COPY docs/fixtures/text-policy.json docs/fixtures/
RUN dotnet publish services/Media/SCDC.Media.Api/SCDC.Media.Api.csproj -c Release -o /app/publish /p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 DOTNET_EnableDiagnostics=0
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "SCDC.Media.Api.dll"]
