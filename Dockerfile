FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/CrDigital.Api/CrDigital.Api.csproj ./CrDigital.Api/
RUN dotnet restore ./CrDigital.Api/CrDigital.Api.csproj

COPY src/CrDigital.Api/ ./CrDigital.Api/
RUN dotnet publish ./CrDigital.Api/CrDigital.Api.csproj --configuration Release --output /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "CrDigital.Api.dll"]