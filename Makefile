.DEFAULT_GOAL := help

ENGINE ?= podman
COMPOSE ?= $(ENGINE) compose
COMPOSE_ARGS ?=
PYTHON ?= python3
FROM ?= main
TO ?=
ROLLBACK ?= 0
MESSAGING_ROLLBACK ?= 0
export COMPOSE COMPOSE_ARGS PYTHON SERVICE
export ENGINE
ifneq ($(origin DEV),undefined)
export SCDC_DEV = $(DEV)
endif
export SCDC_ROLLBACK = $(ROLLBACK)
export SCDC_MESSAGING_ROLLBACK = $(MESSAGING_ROLLBACK)
# Only export explicit Make overrides so .env also works with recursive make check.
ifneq ($(origin SAMPLE),undefined)
export SCDC_SAMPLE = $(SAMPLE)
endif
ifneq ($(origin MEDIA_CLOUD),undefined)
export SCDC_MEDIA_CLOUD = $(MEDIA_CLOUD)
endif
ifneq ($(origin ENV_FILE),undefined)
export SCDC_ENV_FILE = $(ENV_FILE)
endif
export SCDC_DOCS_FROM = $(FROM)
export SCDC_DOCS_TO = $(TO)

STACK = $(PYTHON) ops/compose.py

.PHONY: help init setup up migrate preflight build config check test status logs down docs-check docs-sync docs-sync-preview

help:
	@printf '%s\n' \
	  'SCDC — Development (lập trình và demo) và Testing (kiểm thử, CI)' \
	  '' \
	  '  make setup       Chuẩn bị .env, build và chạy Development với 9 dịch vụ' \
	  '  make test        Kiểm tra gateway và Vite trên stack Testing riêng, tự dọn sau khi chạy' \
	  '  MEDIA_CLOUD=1    Bật Media + LiveKit Cloud; điền .env.livekit-cloud trước' \
	  '  SCDC_DEV_TOKENS=true    Trả token thử trong Development khi tắt SMTP' \
	  '  SCDC_MODERATION=1       Bật kiểm duyệt AI và gửi ảnh, tải mô hình nếu thiếu' \
	  '  make up          Kiểm tra database rồi chạy runtime bằng image hiện có' \
	  '  make build       Build lại image sau khi sửa code; sau đó chạy make up' \
	  '  make migrate     Dừng ứng dụng và nâng cấp database; không tự bật writer' \
	  '  make preflight   Kiểm tra cutover và phiên bản schema trước khi chạy' \
	  '  make config      Kiểm tra cấu hình runtime và công cụ' \
	  '  make check       Kiểm tra gateway, API, database và OpenObserve' \
	  '  make status      Xem các container runtime' \
	  '  make logs        Xem 100 dòng log cuối; SERVICE=chat-service để chọn service' \
	  '  make down        Dừng stack, giữ các volume' \
	  '' \
	  '  Podman là mặc định. Dùng ENGINE=docker cho mọi lệnh nếu chọn Docker.' \
	  '  make init tạo .env từ .env.example nếu thiếu. Lưu các tùy chọn SCDC_* trong .env.' \
	  '  SAMPLE=1 bật service mẫu; ROLLBACK=1 dùng image rollback đã xác minh.' \
	  '  ENV_FILE và COMPOSE_ARGS dùng khi cần stack riêng, ví dụ COMPOSE_ARGS="-p scdc-demo".' \
	  '' \
	  '  Tài liệu: make docs-check (cần Python 3).' \
	  '  Nhánh docs cũ: make docs-sync-preview FROM=main TO=<nhánh>, rồi make docs-sync.' \
	  '  Hướng dẫn: docs/guides/development.md'

init:
	$(STACK) init

setup: init
	$(STACK) setup
	$(MAKE) --no-print-directory check

up: init
	$(STACK) up

migrate: init
	$(STACK) migrate

preflight:
	$(STACK) preflight

build: init
	$(STACK) build

config:
	$(STACK) config

check:
	$(STACK) check

test:
	$(STACK) test

status:
	$(STACK) status

logs:
	$(STACK) logs

down:
	$(STACK) down

docs-check:
	$(PYTHON) scripts/check_docs.py

docs-sync:
	$(PYTHON) scripts/sync_docs.py

docs-sync-preview:
	$(PYTHON) scripts/sync_docs.py --dry-run
