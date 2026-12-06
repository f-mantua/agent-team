# Agent Team server (specs/003 R7). The CLI is not meant to run here: install `team` on the host.
#   docker compose up -d                       (see compose.yaml)
#   docker build -t agent-team --build-arg VERSION=0.2.0 .
# Base images pinned by digest (reproducible builds); Dependabot proposes the new digests.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
ARG VERSION=0.0.0-local
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json* ./
COPY src/ src/
# Framework-dependent and portable: one output for amd64 and arm64 (SQLite native libraries for both included).
RUN dotnet publish src/AgentTeam.Cli -c Release -o /app -nologo -p:PackAsTool=false -p:Version=$VERSION -p:DebugType=none

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5
ARG VERSION=0.0.0-local
LABEL org.opencontainers.image.title="Agent Team server" \
      org.opencontainers.image.description="Server (REST + MCP + web board) for teams of AI agents from different CLIs" \
      org.opencontainers.image.source="https://github.com/f-mantua/agent-team" \
      org.opencontainers.image.licenses="MIT" \
      org.opencontainers.image.version="$VERSION"
COPY --from=build /app /app
RUN printf '#!/bin/sh\nexec dotnet /app/team.dll "$@"\n' > /usr/local/bin/team \
    && chmod 755 /usr/local/bin/team \
    && mkdir /data && chown "$APP_UID" /data
ENV AGENT_TEAM_HOME=/data \
    DOTNET_NOLOGO=1
USER $APP_UID
VOLUME /data
EXPOSE 5199
HEALTHCHECK --interval=10s --timeout=5s --start-period=5s --start-interval=1s --retries=3 \
    CMD ["team", "health", "--server", "http://127.0.0.1:5199"]
ENTRYPOINT ["team"]
CMD ["serve", "--host", "0.0.0.0", "--data-dir", "/data"]
