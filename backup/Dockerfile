FROM alpine:3.24

RUN apk upgrade --no-cache && \
    apk add --no-cache postgresql18-client rclone docker-cli curl bash jq rsync

# supercronic — proper cron daemon for Docker (handles SIGTERM correctly)
# Supports both amd64 and arm64 (Oracle Cloud Ampere A1)
ARG TARGETARCH
RUN ARCH=$([ "$TARGETARCH" = "arm64" ] && echo "linux-arm64" || echo "linux-amd64") && \
    curl -fsSL "https://github.com/aptible/supercronic/releases/download/v0.2.47/supercronic-${ARCH}" \
    -o /usr/local/bin/supercronic && chmod +x /usr/local/bin/supercronic

COPY backup.sh /backup.sh
COPY refresh-from-prod.sh /refresh-from-prod.sh
COPY health-watch.sh /health-watch.sh
# Shared webhook helper, sourced by the three scripts above (not run, so no chmod).
COPY notify.sh /notify.sh
COPY crontab /crontab
RUN chmod +x /backup.sh /refresh-from-prod.sh /health-watch.sh

CMD ["supercronic", "/crontab"]
