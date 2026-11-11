# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy solution and csproj files for layer caching
COPY ["Arquis.sln", "./"]
COPY ["src/Arquis.Backend/Arquis.Backend.csproj", "src/Arquis.Backend/"]
COPY ["src/Arquis.Frontend/Arquis.Frontend.csproj", "src/Arquis.Frontend/"]
COPY ["src/Arquis.Migrador/Arquis.Migrador.csproj", "src/Arquis.Migrador/"]

# Restore packages
RUN dotnet restore "src/Arquis.Frontend/Arquis.Frontend.csproj"

# Copy full source and publish
COPY . .
WORKDIR "/src/src/Arquis.Frontend"
RUN dotnet publish "Arquis.Frontend.csproj" -c Release -o /app/publish /p:UseAppHost=false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends \
    curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://0.0.0.0:5180
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 5180

HEALTHCHECK --interval=15s --timeout=5s --start-period=20s --retries=3 \
  CMD curl -f http://localhost:5180/ || exit 1

ENTRYPOINT ["dotnet", "Arquis.Frontend.dll"]
