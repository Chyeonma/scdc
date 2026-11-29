# Match the Microsoft SDK image used by the verified standalone backend builds.
FROM mcr.microsoft.com/dotnet/sdk@sha256:cd28130a4da76d2dc11c360b6d9f18c673d6fe15252f91c073ba358a1318cfb0
RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 \
    && rm -rf /var/lib/apt/lists/*
