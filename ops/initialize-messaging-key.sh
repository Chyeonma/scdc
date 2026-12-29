#!/bin/sh
set -eu
umask 077
if [ ! -e /app/messaging-keys/dm-local-v1.key ]; then
  head -c 32 /dev/urandom > /app/messaging-keys/dm-local-v1.key
fi
test "$(wc -c < /app/messaging-keys/dm-local-v1.key)" -ge 32
content_key=/app/messaging-keys/content-v1.key
if [ ! -e "$content_key" ]; then
  temp_key=$(mktemp /app/messaging-keys/.content-v1.XXXXXX)
  trap 'rm -f "$temp_key"' EXIT
  head -c 32 /dev/urandom > "$temp_key"
  ln "$temp_key" "$content_key" || test -f "$content_key"
fi
test "$(wc -c < "$content_key")" -eq 32
