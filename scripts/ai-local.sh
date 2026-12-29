#!/bin/sh
# Run the AI checkout without reusing the regular scdc project's images or volumes.
set -eu
cd "$(dirname "$0")/.."
action=${1:-up}
media=${MEDIA_CLOUD:-0}
case "$media" in
  0|1) ;;
  *) echo 'MEDIA_CLOUD must be 0 or 1.' >&2; exit 2 ;;
esac
case "$action" in
  setup|up|build|config|status|check|logs|down) ;;
  *) echo 'Usage: scripts/ai-local.sh [setup|up|build|config|status|check|logs|down]' >&2; exit 2 ;;
esac
if [ "$action" = setup ] || [ "$action" = up ]; then
    for file in svm.joblib image.onnx det.onnx vi.onnx vi.yml; do
        if [ ! -s ".local/ai/models/$file" ]; then
            echo "Missing $file. See services/Moderation/README.md for model preparation." >&2
            exit 1
        fi
    done
fi
export SCDC_IMAGE_PREFIX=scdc-ai
export SCDC_WEB_ORIGIN=http://localhost:3001 SCDC_OBSERVE_ORIGIN=http://localhost:5081
export COMPOSE_PARALLEL_LIMIT=${COMPOSE_PARALLEL_LIMIT:-1}
secrets="$HOME/.local/share/scdc-ai"
export SCDC_IDENTITY_DB_SECRET_DIR="$secrets/identity-database-secrets"
export SCDC_COMMUNITY_DB_SECRET_DIR="$secrets/community-database-secrets"
export SCDC_MESSAGING_DB_SECRET_DIR="$secrets/messaging-database-secrets"
export SCDC_REDIS_SECRET_DIR="$secrets/redis-secrets"
export SCDC_RPC_SECRET_DIR="$secrets/rpc-secrets"
overlays="-p scdc-ai -f ops/compose/compose.moderation.yaml -f ops/compose/compose.moderation.local.yaml"
if [ "$media" = 1 ]; then
    export SCDC_MEDIA_SECRET_DIR="$secrets/media-cloud-secrets"
    # The usual dev stack may already own port 5029. Route calls via the web gateway.
    overlays="$overlays -f ops/compose/compose.moderation.media-local.yaml"
fi
mkdir -p .local/ai
exec make "$action" ENGINE=docker MEDIA_CLOUD="$media" ENV_FILE=.local/ai/dev.env \
  COMPOSE_ARGS="$overlays"
