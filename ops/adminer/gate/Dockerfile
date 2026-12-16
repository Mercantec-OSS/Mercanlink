FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Gate.csproj .
RUN dotnet restore
COPY *.cs login.js ./
RUN dotnet publish --no-restore -o /output && cp login.js /output
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /output .
COPY ui/ ./ui/
USER $APP_UID
ENTRYPOINT ["dotnet","Gate.dll"]
