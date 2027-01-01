FROM mcr.microsoft.com/dotnet/sdk:10.0 AS sdk

# ACL integration tests exercise the same provisioner used by make init.
RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /workspace

FROM sdk AS local
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
COPY global.json SCDC.slnx ./
COPY services/ services/
COPY tools/SCDC.DbMigrator/ tools/SCDC.DbMigrator/
COPY docs/contracts/ docs/contracts/
COPY docs/fixtures/ docs/fixtures/
COPY tests/SCDC.Api.Tests/ tests/SCDC.Api.Tests/
COPY tests/SCDC.Media.Tests/ tests/SCDC.Media.Tests/
RUN dotnet build SCDC.slnx -c Release -m:2
COPY scripts/init_redis_secrets.py scripts/test_backend.py scripts/
COPY database/postgres/ database/postgres/
COPY tests/containers/run-backend.sh tests/containers/
CMD ["sh", "tests/containers/run-backend.sh"]

# Historical DM replay mounts its own workspace.
FROM sdk AS legacy
