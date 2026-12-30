# ==========================================
# 1. Build Stage
# ==========================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy file .csproj để restore dependencies trước (tận dụng Docker layer cache)
COPY ["CINEMA_MANAGEMENT.csproj", "./"]
RUN dotnet restore "CINEMA_MANAGEMENT.csproj"

# Copy toàn bộ code và build publish
COPY . .
RUN dotnet publish "CINEMA_MANAGEMENT.csproj" --no-restore -c Release -o /app/publish /p:UseAppHost=false

# ==========================================
# 2. Runtime Stage
# ==========================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
EXPOSE 8080

# Cài curl cho HEALTHCHECK
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*

# Tạo non-root user (security best practice)
RUN useradd --create-home --uid 1001 --user-group appuser

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production

COPY --from=build /app/publish .

# Tạo thư mục lưu DataProtection keys, logs & uploads thuộc quyền sở hữu của appuser
RUN mkdir -p /app/dp_keys /app/logs /app/wwwroot/uploads/movies && chown -R appuser:appuser /app && chmod 700 /app/dp_keys

# Chuyển sang non-root user
USER appuser

HEALTHCHECK --interval=30s --timeout=5s --retries=3 --start-period=10s \
  CMD curl -f http://localhost:8080/ready || exit 1

ENTRYPOINT ["dotnet", "CINEMA_MANAGEMENT.dll"]
