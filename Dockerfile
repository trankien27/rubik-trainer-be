# ================================
# Stage 1: Build
# ================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY RubikTrainer.Api/RubikTrainer.Api.csproj RubikTrainer.Api/

# Restore packages
RUN dotnet restore RubikTrainer.Api/RubikTrainer.Api.csproj

COPY RubikTrainer.Api/ RubikTrainer.Api/

# Build + publish
RUN dotnet publish RubikTrainer.Api/RubikTrainer.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

# ================================
# Stage 2: Runtime
# ================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

RUN groupadd --system appgroup && useradd --system --gid appgroup appuser

COPY --from=build /app/publish .

RUN chown -R appuser:appgroup /app
USER appuser

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production

EXPOSE 8080

ENTRYPOINT ["dotnet", "RubikTrainer.Api.dll"]
