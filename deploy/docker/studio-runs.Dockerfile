# bassia-studio that also runs its agentic runs, in its own container (-run-host local): Studio, the bassia CLI, git and
# a coding agent. For the dev stack (scripts/bassia-local-cloud.ps1 dev-up -Runs) and single-machine setups; in the
# cloud, runs are jobs of their own (worker.Dockerfile).
# Build from the repository root: docker build -f deploy/docker/studio-runs.Dockerfile -t bassia-studio-runs .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish Bassia.Studio/Bassia.Studio.csproj -c Release -o /app \
    && dotnet publish Bassia/Bassia.csproj -c Release -o /opt/bassia

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# The agent's npm package, or none (then BASSIA_STUDIO_AGENT names a command the image has).
ARG AGENT_PACKAGE=@anthropic-ai/claude-code
RUN apt-get update \
    && apt-get install -y --no-install-recommends git ca-certificates \
    && if [ "$AGENT_PACKAGE" != none ]; then \
         apt-get install -y --no-install-recommends nodejs npm && npm install -g "$AGENT_PACKAGE" && npm cache clean --force; \
       fi \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
COPY --from=build /opt/bassia /opt/bassia
RUN printf '#!/bin/sh\nexec dotnet /opt/bassia/Bassia.dll "$@"\n' > /usr/local/bin/bassia && chmod +x /usr/local/bin/bassia
ENV BASSIA_STUDIO_URL=http://0.0.0.0:8080 \
    BASSIA_STUDIO_CACHE=/tmp/bassia-studio-cache \
    BASSIA_STUDIO_RUN_HOST=local \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "/app/bassia-studio.dll"]
