# Builder
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS builder
# Must be declared as ARG to receive `--build-arg DOTNET_CONFIGURATION=...` (CI passes Release).
ARG DOTNET_CONFIGURATION=Release
WORKDIR /App

COPY ["Pontuei.Api/Pontuei.Api.csproj", "Pontuei.Api/"]
COPY ["Pontuei.Shared/Pontuei.Shared.csproj", "Pontuei.Shared/"]

RUN dotnet restore Pontuei.Api/Pontuei.Api.csproj

COPY . .

RUN dotnet publish Pontuei.Api/Pontuei.Api.csproj -c "${DOTNET_CONFIGURATION}" -o out

# Final image
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /App
# Safe default; docker-compose overrides it from .env (ASPNETCORE_ENVIRONMENT).
ENV ASPNETCORE_ENVIRONMENT=Production
ENV ASPNETCORE_URLS=http://+:5000

COPY --from=builder /App/out .

EXPOSE 5000
ENTRYPOINT ["dotnet", "Pontuei.Api.dll"]