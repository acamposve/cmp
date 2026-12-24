# ============================================================================
# Imagen de producción del frontend de CMP (Doc 15 §3.2, Doc 17 §3.5).
#
# Multi-etapa: build de Vite con Node 22 y nginx unprivileged (usuario no-root,
# superficie mínima). El contexto de build es la RAÍZ del monorepo:
#   docker build -f deploy/docker/frontend.Dockerfile -t cmp-frontend:local .
#
# Trivy analiza esta imagen en CI (job container-security de ci.yml).
# ============================================================================

# ---------------------------------------------------------------------------
# Etapa 1: build de la SPA (Vite + TypeScript)
# ---------------------------------------------------------------------------
FROM node:22-alpine AS build
WORKDIR /fe
COPY src/frontend/package.json src/frontend/package-lock.json ./
RUN npm ci
COPY src/frontend/ ./
# La URL del API se inyecta en runtime vía VITE_API_BASE_URL (build arg con
# valor por defecto relativo, servido detrás del mismo dominio/proxy).
ARG VITE_API_BASE_URL=/api
ENV VITE_API_BASE_URL=$VITE_API_BASE_URL
RUN npm run build

# ---------------------------------------------------------------------------
# Etapa 2: nginx unprivileged (no-root, alpine mínimo)
# ---------------------------------------------------------------------------
FROM nginxinc/nginx-unprivileged:alpine AS final
# Parches de seguridad de la base alpine (busybox/openssl/libxml2): Trivy exige
# cero HIGH/CRITICAL con arreglo disponible; los sin arreglo se documentan.
USER root
RUN apk upgrade --no-cache && rm -rf /var/cache/apk/*
USER 101
COPY deploy/docker/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /fe/dist /usr/share/nginx/html
EXPOSE 8080
ENTRYPOINT ["nginx"]
CMD ["-g", "daemon off;"]
