#!/bin/sh
set -eu
umask 077
fingerprint_key=/app/messaging-keys/dm-local-v1.key
content_key=/app/messaging-keys/content-v1.key
check_fingerprint() {
  if [ ! -f "$fingerprint_key" ] || ! test "$(wc -c < "$fingerprint_key")" -ge 32; then
    echo 'Missing or invalid dm-local-v1.key. Check the Messaging key volume.' >&2
    exit 1
  fi
}
check_content() {
  if [ ! -f "$content_key" ] || ! test "$(wc -c < "$content_key")" -eq 32; then
    echo 'Invalid content-v1.key. Restore the existing 32-byte key.' >&2
    exit 1
  fi
}
case "$#:${1:-}" in
  '0:') ;;
  '1:--check'|'1:--check-upgrade'|'1:--check-bootstrap')
    # Read-only checks. Exit 42 asks the caller to verify that both columns are plaintext.
    if [ "$1" != --check-bootstrap ] || [ -e "$fingerprint_key" ]; then
      check_fingerprint
    fi
    if [ ! -e "$content_key" ]; then
      if [ "$1" != --check ]; then exit 42; fi
      echo 'Missing content-v1.key. Check the key volume or migrate an older database.' >&2
      exit 1
    fi
    check_content
    exit 0 ;;
  *) echo 'Unknown messaging key operation.' >&2; exit 2 ;;
esac
if [ ! -e "$fingerprint_key" ]; then
  head -c 32 /dev/urandom > "$fingerprint_key"
fi
check_fingerprint
if [ ! -e "$content_key" ]; then
  temp_key=$(mktemp /app/messaging-keys/.content-v1.XXXXXX)
  trap 'rm -f "$temp_key"' EXIT
  head -c 32 /dev/urandom > "$temp_key"
  ln "$temp_key" "$content_key" || test -f "$content_key"
fi
check_content
