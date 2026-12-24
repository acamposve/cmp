# ============================================================================
# Imagen de producción del API de CMP (Doc 15 §3.2, Doc 17 §3.5).
#
# Multi-etapa: restauración con caché de capas, publicación Release y runtime
# chiseled (sin shell, sin gestor de paquetes, usuario no-root app:app UID 1654).
# El contexto de build es la RAÍZ del monorepo:
#   docker build -f deploy/docker/Cmp.Api.Dockerfile -t cmp-api:local .
#
# Trivy analiza esta imagen en CI (job container-security de ci.yml).
# ============================================================================

# ---------------------------------------------------------------------------
# Etapa 1: restauración (capa cacheable; solo cambia si un csproj cambia)
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS restore
WORKDIR /src
COPY CMP.slnx ./
COPY Directory.Build.props Directory.Packages.props global.json ./
COPY src/api/Cmp.Api/Cmp.Api.csproj src/api/Cmp.Api/
COPY src/worker/Cmp.Worker/Cmp.Worker.csproj src/worker/Cmp.Worker/
COPY src/buildingblocks/ ./src/buildingblocks/
COPY src/modules/ ./src/modules/
# Se restaura el proyecto del host (no la solución): CMP.slnx referencia los
# proyectos de pruebas, que no forman parte de la imagen de producción.
RUN dotnet restore src/api/Cmp.Api/Cmp.Api.csproj

# ---------------------------------------------------------------------------
# Etapa 2: publicación Release
# ---------------------------------------------------------------------------
FROM restore AS publish
COPY src/ ./src/
RUN dotnet publish src/api/Cmp.Api/Cmp.Api.csproj \
    --configuration Release --no-restore -o /app/publish

# ---------------------------------------------------------------------------
# Etapa 3: runtime chiseled (no-root, superficie mínima)
# ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_gcServer=1
# El runtime chiseled ya corre como UID 1654 (app); se declara explícitamente
# para que Trivy/auditoría lo verifique y para orquestadores externos.
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "Cmp.Api.dll"]
