#!/bin/sh
# One-shot setup of the reviewer demo (docker-compose.demo.yml), run before the API starts:
#  1. a self-signed HTTPS certificate for localhost, created once in the "certs" volume (never in an image);
#  2. ownership of the volumes the API writes or reads as the non-root user "app" (UID 1654);
#  3. the EF Core migrations (the bundle creates the database if needed and applies only what is missing).
set -eu

if [ ! -f /certs/localhost.pem ]; then
  echo "Creating a self-signed HTTPS certificate for localhost"
  dotnet dev-certs https --format PEM --no-password --export-path /certs/localhost.pem
fi
chown -R 1654:1654 /certs /keys
chmod 600 /certs/localhost.key

echo "Applying database migrations"
/init/efbundle --connection "$ConnectionStrings__Attendance"
