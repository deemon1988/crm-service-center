FROM node:22-bookworm-slim AS web-build
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:8.0-bookworm-slim AS server-build
WORKDIR /src
COPY server/Crm.csproj server/
RUN dotnet restore server/Crm.csproj
COPY server/ server/
COPY --from=web-build /src/server/wwwroot/ server/wwwroot/
RUN dotnet publish server/Crm.csproj -c Release --no-restore -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:8.0-bookworm-slim AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends fonts-dejavu-core postgresql-client \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=server-build /app/publish/ ./
COPY migrations/ ./migrations/
COPY scripts/render-start.sh ./render-start.sh
RUN chmod +x ./render-start.sh
ENV CRM_FONT=/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf
EXPOSE 10000
ENTRYPOINT ["./render-start.sh"]
