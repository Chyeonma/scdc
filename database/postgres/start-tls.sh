#!/bin/sh
set -eu

tls_dir="/var/lib/postgresql/tls"
cert="${tls_dir}/server.crt"
key="${tls_dir}/server.key"

if [ ! -s "$cert" ] || [ ! -s "$key" ]; then
  mkdir -p "$tls_dir"
  if ! command -v openssl >/dev/null 2>&1; then
    apk add --no-cache openssl >/dev/null
  fi
  openssl req -x509 -newkey rsa:2048 -nodes \
    -keyout "$key" \
    -out "$cert" \
    -days 825 \
    -subj "/CN=scdc-postgres" \
    -addext "subjectAltName=DNS:postgres,DNS:identity-postgres,DNS:localhost,IP:127.0.0.1" >/dev/null 2>&1
fi

chown postgres:postgres "$tls_dir" "$cert" "$key"
chmod 700 "$tls_dir"
chmod 600 "$key"
chmod 644 "$cert"

exec docker-entrypoint.sh postgres \
  -c ssl=on \
  -c ssl_cert_file="$cert" \
  -c ssl_key_file="$key" \
  -c ssl_min_protocol_version=TLSv1.2 \
  "$@"

