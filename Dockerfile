# Agent Team server (specs/003 R7). The CLI is not meant to run here: install `team` on the host.
#   docker compose up -d                       (see compose.yaml)
#   docker build -t agent-team --build-arg VERSION=0.2.0 .
# Base images pinned by digest (reproducible builds); Dependabot proposes the new digests.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
ARG VERSION=0.0.0-local
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json* ./
COPY src/ src/
# Framework-dependent and portable: one output for amd64 and arm64 (SQLite native libraries for both included).
RUN dotnet publish src/AgentTeam.Cli -c Release -o /app -nologo -p:PackAsTool=false -p:Version=$VERSION -p:DebugType=none

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21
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
