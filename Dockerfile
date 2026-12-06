# Dockerfile All-in-One para demonstracao e avaliacao rapida (API + Blazor + SQLite em um unico container)
# Build: docker build -t walletflow .
# Run:   docker run --name walletflow -p 5087:5087 -p 5250:5250 walletflow

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["Directory.Build.props", "./"]
COPY ["WalletFlow/WalletFlow.csproj", "WalletFlow/"]
COPY ["WalletFlow.Blazor/WalletFlow.Blazor/WalletFlow.Blazor.csproj", "WalletFlow.Blazor/WalletFlow.Blazor/"]
COPY ["WalletFlow.Blazor/WalletFlow.Blazor.Client/WalletFlow.Blazor.Client.csproj", "WalletFlow.Blazor/WalletFlow.Blazor.Client/"]
COPY ["WalletFlow.Application/WalletFlow.Application.csproj", "WalletFlow.Application/"]
COPY ["WalletFlow.Domain/WalletFlow.Domain.csproj", "WalletFlow.Domain/"]
COPY ["WalletFlow.Infrastructure/WalletFlow.Infrastructure.csproj", "WalletFlow.Infrastructure/"]

RUN dotnet restore "WalletFlow/WalletFlow.csproj" \
    && dotnet restore "WalletFlow.Blazor/WalletFlow.Blazor/WalletFlow.Blazor.csproj"

COPY ["WalletFlow/", "WalletFlow/"]
COPY ["WalletFlow.Blazor/", "WalletFlow.Blazor/"]
COPY ["WalletFlow.Application/", "WalletFlow.Application/"]
COPY ["WalletFlow.Domain/", "WalletFlow.Domain/"]
COPY ["WalletFlow.Infrastructure/", "WalletFlow.Infrastructure/"]

RUN dotnet publish "WalletFlow/WalletFlow.csproj" -c Release -o /app/publish/api /p:UseAppHost=false \
    && dotnet publish "WalletFlow.Blazor/WalletFlow.Blazor/WalletFlow.Blazor.csproj" -c Release -o /app/publish/blazor /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# curl (healthcheck), tzdata (fuso America/Sao_Paulo) e fontes para geracao de PDF pelo QuestPDF
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl tzdata libfontconfig1 fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /app/api /app/blazor /data/dpkeys \
    && chown -R $APP_UID:$APP_UID /app /data

COPY --from=build --chown=$APP_UID:$APP_UID /app/publish/api /app/api
COPY --from=build --chown=$APP_UID:$APP_UID /app/publish/blazor /app/blazor
COPY --chown=$APP_UID:$APP_UID ["scripts/docker-allinone-entrypoint.sh", "/app/entrypoint.sh"]

# Normaliza quebras de linha (LF) caso o repositorio tenha sido clonado com CRLF no Windows
RUN sed -i 's/\r$//' /app/entrypoint.sh && chmod +x /app/entrypoint.sh

USER $APP_UID

EXPOSE 5087 5250

ENV ASPNETCORE_ENVIRONMENT=Development \
    API_PORT=5250 \
    BLAZOR_PORT=5087 \
    DATA_DIR=/data

VOLUME ["/data"]

HEALTHCHECK --interval=30s --timeout=5s --start-period=25s --retries=3 \
    CMD curl -fsS http://127.0.0.1:5250/health >/dev/null && curl -fsS http://127.0.0.1:5087/health >/dev/null || exit 1

ENTRYPOINT ["/app/entrypoint.sh"]
