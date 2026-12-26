# -------- Build Stage --------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj and restore as distinct layers
COPY LinguaReadApi.csproj ./
RUN dotnet restore LinguaReadApi.csproj

# Copy the rest of the source code
COPY . ./

# Publish the application
RUN dotnet publish LinguaReadApi.csproj -c Release -o /app/publish

# -------- Runtime Stage --------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

# Install PostgreSQL client for pg_dump and pg_restore
USER root
RUN set -e; \
    APT_OPTS="-o Acquire::Retries=3 -o Acquire::http::Timeout=20 -o Acquire::https::Timeout=20"; \
    # Fail fast if the default Ubuntu mirror is unreachable on CI runners, then fall back to the Azure Ubuntu mirror.
    # Only archive/security.ubuntu.com are rewritten so Debian and ARM64 ports.ubuntu.com stay untouched.
    if ! apt-get -o APT::Update::Error-Mode=any -o Acquire::Retries=0 -o Acquire::http::Timeout=5 -o Acquire::https::Timeout=5 update; then \
        for f in /etc/apt/sources.list /etc/apt/sources.list.d/ubuntu.sources; do \
            if [ -f "$f" ]; then \
                sed -i -E 's#https?://(archive|security)\.ubuntu\.com/ubuntu#http://azure.archive.ubuntu.com/ubuntu#g' "$f"; \
            fi; \
        done; \
        apt-get $APT_OPTS -o APT::Update::Error-Mode=any update; \
    fi; \
    # Add PostgreSQL repo setup for version 18 client tools.
    # Derive the pgdg suite from the base image's own codename (e.g. "noble" on the
    # Ubuntu-based .NET 10 images, "bookworm" on the Debian-based .NET 8 images) so this
    # keeps working when the base distro changes across .NET major versions.
    apt-get $APT_OPTS install -y --no-install-recommends curl ca-certificates gnupg lsb-release; \
    (curl -fsSL --connect-timeout 15 --max-time 45 --retry 3 --retry-delay 2 --retry-all-errors https://apt.postgresql.org/pub/repos/apt/ACCC4CF8.asc -o /tmp/pgdg.asc || \
     curl -fsSL --connect-timeout 15 --max-time 45 --retry 3 --retry-delay 2 --retry-all-errors https://www.postgresql.org/media/keys/ACCC4CF8.asc -o /tmp/pgdg.asc); \
    gpg --dearmor -o /usr/share/keyrings/postgresql-archive-keyring.gpg /tmp/pgdg.asc; \
    rm -f /tmp/pgdg.asc; \
    echo "deb [signed-by=/usr/share/keyrings/postgresql-archive-keyring.gpg] https://apt.postgresql.org/pub/repos/apt $(lsb_release -cs)-pgdg main" > /etc/apt/sources.list.d/pgdg.list; \
    apt-get $APT_OPTS -o APT::Update::Error-Mode=any update; \
    # Install specific client version
    apt-get $APT_OPTS install -y --no-install-recommends postgresql-client-18; \
    rm -rf /var/lib/apt/lists/*

# Create the directories the application needs at runtime and ensure correct ownership
RUN mkdir -p /app/wwwroot/audio_lessons /app/wwwroot/audiobooks /app/wwwroot/epub_assets /app/wwwroot/hardcover-covers /app/keys /app/.personal-backup && \
    chown -R app:app /app/wwwroot/audio_lessons /app/wwwroot/audiobooks /app/wwwroot/epub_assets /app/wwwroot/hardcover-covers /app/keys /app/.personal-backup

# Copy published output from build stage
COPY --from=build /app/publish ./

# Change ownership of the rest of the app directory to the app user
RUN chown -R app:app /app

USER app

# Expose port 5000 (as set in Program.cs)
EXPOSE 5000

# Set environment variables for ASP.NET Core
ENV ASPNETCORE_URLS=http://+:5000

# Entrypoint
ENTRYPOINT ["dotnet", "LinguaReadApi.dll"]