#!/bin/sh
set -eu

tls_dir="/etc/nginx/tls"
cert="${tls_dir}/localhost.crt"
key="${tls_dir}/localhost.key"

if [ ! -s "$cert" ] || [ ! -s "$key" ]; then
  mkdir -p "$tls_dir"
  openssl req -x509 -newkey rsa:2048 -nodes \
    -keyout "$key" \
    -out "$cert" \
    -days 825 \
    -subj "/CN=localhost" \
    -addext "subjectAltName=DNS:localhost,IP:127.0.0.1" >/dev/null 2>&1
  chmod 600 "$key"
  chmod 644 "$cert"
fi

