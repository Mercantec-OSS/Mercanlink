FROM node:24-alpine AS ui
WORKDIR /ui
COPY ui/package*.json ./
RUN npm ci --no-fund --no-audit
COPY ui/ .
RUN npm run build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Gate.csproj .
RUN dotnet restore
COPY *.cs login.js ./
RUN dotnet publish --no-restore -o /output && cp login.js /output
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /output .
COPY --from=ui /ui/dist/ ./ui/
COPY ui/index.html ./ui/
USER $APP_UID
ENTRYPOINT ["dotnet","Gate.dll"]
