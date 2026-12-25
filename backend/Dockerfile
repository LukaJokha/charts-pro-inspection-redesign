# Build context: repository root (see docker-compose.yml).

# 1. Web client (React + Vite), built into static files.
FROM node:22-alpine AS web
WORKDIR /src
COPY package.json package-lock.json .npmrc ./
COPY packages/shared/package.json packages/shared/
COPY web/package.json web/
# No install scripts: the root one applies patches to the phone app's packages, which are not in this image.
RUN npm install --workspace web --workspace @inspection/shared --no-audit --no-fund --ignore-scripts
COPY packages/shared packages/shared
COPY web web
RUN npm run build --workspace web

# 2. API.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY Directory.Build.props ./
COPY backend/Inspection.Api/Inspection.Api.csproj backend/Inspection.Api/
COPY backend/Inspection.Drawings/Inspection.Drawings.csproj backend/Inspection.Drawings/
RUN dotnet restore backend/Inspection.Api/Inspection.Api.csproj
COPY backend/Inspection.Drawings backend/Inspection.Drawings
COPY backend/Inspection.Api backend/Inspection.Api
RUN dotnet publish backend/Inspection.Api/Inspection.Api.csproj -c Release -o /out --no-restore -p:OpenApiGenerateDocuments=false

# 3. Runtime: the API serves /api/v1 and the web client from wwwroot.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=api /out .
COPY --from=web /src/web/dist ./wwwroot
COPY fixtures ./fixtures
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Inspection.Api.dll"]
