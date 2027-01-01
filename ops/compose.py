#!/usr/bin/env python3
"""Run Development (including demos) or start the isolated Testing gateway checks."""

import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import sys
import time
import uuid
from urllib.parse import urlsplit

ROOT = Path(__file__).resolve().parents[1]
WRITERS = ("web-client", "community-service", "chat-service", "identity-service")
INFRASTRUCTURE = ("postgres", "identity-postgres", "auth-redis")
FEATURES = ("SCDC_MODERATION", "SCDC_MEDIA_CLOUD", "SCDC_SAMPLE")
CHECK_ORIGINS = ("SCDC_WEB_ORIGIN", "SCDC_OBSERVE_ORIGIN")
STANDALONE = ("doctor", "test", "test-backend", "test-frontend", "preview-up", "preview-down")
DEVELOPMENT = ("init", "setup", "up", "build", "config", "preflight", "migrate", "check", "status", "logs", "down")


def development_options(command, environment):
    # Let Compose handle quotes, comments, interpolation and shell precedence before
    # choosing overlays. Do not source .env or dump the entire host environment.
    names = FEATURES + CHECK_ORIGINS
    model = {"services": {"options": {"image": "scratch", "environment": names}}}
    try:
        result = subprocess.run([*command, "-f", "-", "config", "--format", "json"],
                                input=json.dumps(model).encode(), cwd=ROOT, env=environment,
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, check=True)
        values = json.loads(result.stdout)["services"]["options"]["environment"]
    except (subprocess.CalledProcessError, json.JSONDecodeError, KeyError) as error:
        raise RuntimeError("Cannot read Development options. Check the Compose provider and env file.") from error
    return {key: values[key] for key in names if values.get(key)}


def validate_origin(value, name, *, allow_http=True):
    try:
        origin = urlsplit(value)
        # urlsplit defers port syntax and range checks until the property is read.
        _ = origin.port
    except ValueError:
        raise ValueError(f"Invalid {name}.") from None
    if (origin.scheme not in ("http", "https") or not origin.hostname or origin.username is not None
            or origin.path not in ("", "/") or origin.query or origin.fragment or any(c.isspace() for c in value)):
        raise ValueError(f"Invalid {name}.")
    if not allow_http and origin.scheme != "https":
        raise ValueError(f"{name} requires HTTPS outside Development.")
    return value.rstrip("/")


def check_http(url):
    # A published port can accept TCP before Nginx has finished loading its config.
    print("Checking " + url, flush=True)
    deadline = time.monotonic() + 45
    while True:
        response = subprocess.run(["curl", "--silent", "--output", os.devnull, "--write-out", "%{http_code}",
                                   "--connect-timeout", "2", "--max-time", "5", url], stdout=subprocess.PIPE)
        if response.returncode == 0 and response.stdout == b"200":
            return
        if time.monotonic() >= deadline:
            reason = f"curl exit {response.returncode}" if response.returncode else f"HTTP {response.stdout.decode()}"
            raise RuntimeError(f"Health check failed for {url} ({reason}). Inspect status and logs.")
        time.sleep(1)


def validate_identity(environment):
    # Check effective values after all overlays. Identity still validates certificates at startup.
    mode = environment.get("DOTNET_ENVIRONMENT") or environment.get("ASPNETCORE_ENVIRONMENT") or "Production"
    development = mode.lower() == "development"
    email = "Modules__Identity__Email__"
    validate_origin(environment.get(email + "PublicOrigin", ""), "Identity email PublicOrigin", allow_http=development)
    if not development and not environment.get(email + "KeyCertificatePath", "").startswith("/"):
        raise ValueError("Identity requires an email key certificate outside Development, even with SMTP off.")
    tokens = environment.get("Modules__Identity__ExposeDevelopmentTokens", "false").lower()
    if tokens not in ("true", "false"):
        raise ValueError("SCDC_DEV_TOKENS must be true or false.")
    if tokens == "true" and (not development or environment.get(email + "Enabled", "").lower() == "true"):
        raise ValueError("Development tokens require Development with SMTP disabled.")


class Stack:
    def __init__(self, arguments=(), environment=None):
        self.environment = dict(os.environ if environment is None else environment)
        self.rollback = self.environment.get("SCDC_ROLLBACK", "0") == "1"
        self.messaging_rollback = self.environment.get("SCDC_MESSAGING_ROLLBACK", "0") == "1"
        if self.environment.get("SCDC_DEV", "1") != "1":
            raise ValueError("SCDC_DEV=0 is retired. Unset it and use up for existing Development images "
                             "or test for isolated Testing.")
        env_file = Path(self.environment.get("SCDC_ENV_FILE", ".env")).expanduser()
        self.env_file = ROOT / env_file
        self.command = shlex.split(self.environment.get("COMPOSE", self.environment.get("ENGINE", "podman") + " compose"))
        if not self.command:
            raise ValueError("COMPOSE must name a Compose command")
        self.command += ["--project-directory", str(ROOT), "--env-file", str(self.env_file)]
        self.options = (development_options(self.command, self.environment) if self.env_file.is_file()
                        else {k: self.environment[k] for k in FEATURES + CHECK_ORIGINS if self.environment.get(k)})
        for key in FEATURES:
            if self.options.get(key, "0") not in ("0", "1"):
                raise ValueError(f"{key} must be 0 or 1.")
        self.sample = self.options.get("SCDC_SAMPLE") == "1"
        self.media = self.options.get("SCDC_MEDIA_CLOUD") == "1"
        self.moderation = not self.messaging_rollback and self.options.get("SCDC_MODERATION") == "1"
        self.writers = WRITERS + (("media-service",) if self.media else ())
        self.command += ["-f", str(ROOT / "compose.yaml"), "-f", str(ROOT / "compose.dev.yaml")]
        if self.moderation:
            self.command += ["-f", str(ROOT / "ops/compose/compose.moderation.yaml")]
        if self.sample:
            self.command += ["-f", str(ROOT / "ops/compose/compose.sample.yaml")]
        if self.media:
            self.command += ["-f", str(ROOT / "ops/compose/compose.media-cloud.yaml")]
            self.command += ["-f", str(ROOT / "ops/compose/compose.media-cloud.dev.yaml")]
        self.overrides = shlex.split(self.environment.get("COMPOSE_ARGS", "")) + list(arguments)
        if self.rollback:
            self.overrides += ["-f", str(ROOT / "ops/compose/compose.community-rollback.yaml")]

        if self.messaging_rollback:
            self.overrides += ["-f", str(ROOT / "ops/compose/compose.messaging-rollback.yaml")]

    def run(self, *arguments, tools=False, quiet=False, capture=False):
        command = list(self.command)
        if tools:
            command += ["-f", str(ROOT / "ops/compose/compose.prepare.yaml")]
        command += self.overrides + list(arguments)
        if not quiet and not capture:
            print("+ compose " + shlex.join(arguments), flush=True)
        return subprocess.run(command, cwd=ROOT, env=self.environment, check=True,
                              stdout=subprocess.PIPE if capture else subprocess.DEVNULL if quiet else None,
                              stderr=subprocess.DEVNULL if quiet or capture else None)

    def tool(self, name, *arguments):
        self.run("run", "--rm", "--no-deps", "-T", name, *arguments, tools=True)

    def resolved_config(self):
        # The resolved document can contain credentials. Never log it or raw interpolation errors.
        try:
            return json.loads(self.run("config", "--format", "json", capture=True).stdout)
        except (subprocess.CalledProcessError, json.JSONDecodeError) as error:
            raise RuntimeError("Cannot resolve Compose configuration. Check the env file, overlays and "
                               "required variables. Run init separately on a new machine.") from error

    def health_origins(self):
        return (validate_origin(self.options.get("SCDC_WEB_ORIGIN", "http://localhost:3000"), "SCDC_WEB_ORIGIN"),
                validate_origin(self.options.get("SCDC_OBSERVE_ORIGIN", "http://localhost:5080"), "SCDC_OBSERVE_ORIGIN"))

    def validate(self, *, require_files=False):
        self.health_origins()
        config = self.resolved_config()
        validate_identity(config["services"]["identity-service"]["environment"])
        self.run("config", "--quiet", tools=True, quiet=True)
        if require_files:
            for name, secret in config.get("secrets", {}).items():
                if "file" in secret:
                    path = Path(secret["file"])
                    if not path.is_file() or not path.stat().st_size:
                        raise RuntimeError(f"Missing or empty secret {name}. Check the project and secret "
                                           "directories before starting services.")

    def serving(self):
        result = self.run("ps", "--services", "--filter", "status=running", capture=True)
        running = set(result.stdout.decode().splitlines())
        return bool(running.intersection(self.writers))

    def start_infrastructure(self):
        self.run("up", "-d", "--no-build", *INFRASTRUCTURE, *(("media-postgres",) if self.media else ()))
        self.wait_infrastructure()
        if self.media:
            self.run("exec", "-T", "media-postgres", "psql", "-U", "scdc_media_admin",
                     "-d", "scdc_media", "-f", "/opt/scdc/media/002-group-calls.sql")

    def wait_infrastructure(self):
        probes = (
            ("postgres", "sh", "-ec", 'pg_isready -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"'),
            ("identity-postgres", "sh", "-ec", 'pg_isready -h 127.0.0.1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"'),
            ("auth-redis", "sh", "-ec", "REDISCLI_AUTH=$(cat /run/secrets/redis_reader_password) "
             "redis-cli --user scdc_reader ping | grep -q PONG"),
        )
        if self.media:
            probes += (("media-postgres", "sh", "-ec", 'pg_isready -h 127.0.0.1 -U scdc_media_admin -d scdc_media'),)
        timeout = float(self.environment.get("SCDC_STARTUP_TIMEOUT", "120"))
        if timeout <= 0:
            raise ValueError("SCDC_STARTUP_TIMEOUT must be positive")
        deadline = time.monotonic() + timeout
        for probe in probes:
            print("Waiting for " + probe[0], flush=True)
            while True:
                try:
                    self.run("exec", "-T", *probe, quiet=True)
                    break
                except subprocess.CalledProcessError:
                    if time.monotonic() >= deadline:
                        raise RuntimeError("Infrastructure did not become ready: " + probe[0])
                    time.sleep(1)

    def gates(self):
        self.tool("identity-cutover-gate")
        self.tool("messaging-cutover-gate", *(["--rollback"] if self.messaging_rollback else []))
        self.tool("community-cutover-gate", *(["--rollback"] if self.rollback else []))

    def preflight(self, *, upgrade=False):
        self.gates()
        # Upgrades may apply pending versions, but must never accept an altered checksum.
        mode = "--check-upgrade" if upgrade else "--check"
        self.tool("identity-email-migration", mode)
        self.tool("identity-account-migration", mode)
        if not self.rollback:
            self.tool("community-admission-migration", mode)
        self.run("run", "--rm", "--no-deps", "-T", "--entrypoint", "/bin/sh", "identity-service",
                 "-ec", """
check_file() {
    if ! test -f "$1" || ! test -r "$1" || ! test -s "$1"; then
        echo 'Missing, empty or unreadable Identity key or email credential.' >&2
        exit 1
    fi
}
check_file "$Modules__Identity__PrivateKeyPath"
check_file "$Authentication__Jwt__PublicKeyDirectory/$Modules__Identity__SigningKeyId.pub.pem"
for file in "$Modules__Identity__Email__KeyCertificatePath" "$Modules__Identity__Email__KeyCertificatePasswordFile" "$Modules__Identity__Email__AppPasswordFile"; do
    if test -n "$file"; then check_file "$file"; fi
done""")
        if not self.messaging_rollback:
            self.check_messaging_keys(mode)

    def check_messaging_keys(self, mode):
        try:
            self.tool("messaging-keygen", mode)
        except subprocess.CalledProcessError as error:
            if mode == "--check" or error.returncode != 42:
                raise
            # Only a new or plaintext database may get a new content key.
            self.tool("messaging-cutover-gate", "--require-plaintext")

    def prepare(self):
        self.tool("identity-keygen")
        self.tool("messaging-cursor-keygen")
        self.tool("community-database-init")
        self.tool("messaging-database-init")
        self.check_messaging_keys("--check-bootstrap")
        self.tool("messaging-keygen")

    def init(self):
        if not shutil.which("openssl", path=self.environment.get("PATH")):
            raise RuntimeError("OpenSSL is required. Add it to PATH before running init.")
        if not self.env_file.exists():
            descriptor = os.open(self.env_file, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
            with os.fdopen(descriptor, "wb") as config:
                config.write((ROOT / ".env.example").read_bytes())
        mounts = self.resolved_config()["secrets"]
        scripts = (
            ("messaging_database_secrets", "messaging_database_password", ()),
            ("identity_database_secrets", "identity_database_password", ()),
            ("rpc_certificates", "rpc_ca", ("--add-media" if self.media else "--add-community",)),
            ("redis_secrets", "redis_acl", ()),
            ("community_database_secrets", "community_database_password", ("--env-file", str(self.env_file))),
        )
        if self.media:
            scripts += (("media_cloud_secrets", "media_database_password",
                         ("--env-file", self.environment.get("SCDC_LIVEKIT_ENV_FILE", ".env.livekit-cloud"))),)
        for script, mount, arguments in scripts:
            subprocess.run([sys.executable, str(ROOT / "scripts" / ("init_" + script + ".py")),
                            str(Path(mounts[mount]["file"]).parent), "--label-for-containers", *arguments],
                           cwd=ROOT, env=self.environment, check=True)

    def prepare_models(self):
        models = ROOT / ".local" / "ai" / "models"
        required = ("image.onnx", "det.onnx", "vi.onnx", "vi.yml", "svm.joblib")
        if all((models / name).is_file() and (models / name).stat().st_size for name in required):
            return
        print("Preparing moderation models for first use. This requires network access.", flush=True)
        self.run("build", "moderation-prepare")
        self.tool("moderation-prepare")

    def selected_services(self, *, build=False):
        requested = self.environment.get("SERVICE", "").split()
        if requested:
            available = self.resolved_config()["services"]
            if any(name not in available or (build and "build" not in available[name]) for name in requested):
                choices = sorted(key for key, value in available.items() if not build or "build" in value)
                raise ValueError("Choose SERVICE from: " + ", ".join(choices))
        return requested

    def execute(self, action, *, skip_build=False):
        if action in ("setup", "migrate") and (self.rollback or self.messaging_rollback):
            raise ValueError("Rollback uses verified owner images: run up with ROLLBACK=1; do not prepare or migrate it")
        if action in ("setup", "up", "migrate", "preflight"):
            self.validate(require_files=True)
            if action == "preflight":
                self.wait_infrastructure()
                self.preflight()
                return
            if action == "setup" and not skip_build:
                self.run("build")
            # Never recreate infrastructure or stop a working stack just to discover drift.
            # An initial setup has no running writers, keys or schema to inspect yet.
            if self.serving():
                self.preflight(upgrade=action in ("setup", "migrate"))
            if self.moderation and action in ("setup", "up"):
                self.prepare_models()
            self.run("stop", *self.writers)
            self.start_infrastructure()
            if action == "setup":
                self.prepare()
            if action in ("setup", "migrate"):
                self.gates()
                if action == "migrate":
                    self.check_messaging_keys("--check-upgrade")
                    self.tool("messaging-keygen")
                self.tool("identity-email-migration")
                self.tool("identity-account-migration")
                self.tool("community-admission-migration")
            self.preflight()
            if action in ("setup", "migrate"):
                self.tool("chat-service", "--encrypt-message-storage")
            if action in ("setup", "up"):
                self.run("up", "-d", "--no-build", "--remove-orphans")
        elif action == "init":
            self.init()
        elif action == "build":
            self.run("build", *self.selected_services(build=True))
        elif action == "config":
            self.validate()
            print("Development configuration OK.")
        elif action == "status":
            self.run("ps", "-a")
        elif action == "logs":
            self.run("logs", "--tail=100", *self.selected_services())
        elif action == "down":
            self.run("down", "--remove-orphans")
        elif action == "check":
            web, observe = self.health_origins()
            for url in [web + path for path in ("/", "/healthz", "/health", "/api/v1/health",
                        "/api/v1/health/access", "/api/v1/health/community/access",
                        "/api/v1/health/identity/access")] + [observe + "/healthz"]:
                check_http(url)
            self.run("exec", "-T", "postgres", "sh", "-ec", 'pg_isready -U "$POSTGRES_USER" -d "$POSTGRES_DB"')
            self.run("exec", "-T", "identity-postgres", "sh", "-ec", 'pg_isready -U "$POSTGRES_USER" -d "$POSTGRES_DB"')
            self.run("exec", "-T", "web-client", "nginx", "-t")
            if self.media:
                check_http(web + "/api/v1/media/health/ready")
        else:
            raise ValueError("Unknown action: " + action)


def doctor(engine):
    """Check prerequisites without provisioning secrets, volumes or models."""
    missing = [tool for tool in (engine, "openssl", "curl") if not shutil.which(tool)]
    if missing:
        raise RuntimeError("Missing from PATH: " + ", ".join(missing))
    if subprocess.run([engine, "info"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL).returncode:
        raise RuntimeError(f"Cannot reach {engine}. Start the engine and check its connection.")
    env = dict(os.environ)
    if not (ROOT / Path(env.get("SCDC_ENV_FILE", ".env")).expanduser()).is_file():
        env["SCDC_ENV_FILE"] = ".env.example"
        print("Using .env.example for inspection. Run setup to initialize Development.")
    Stack(environment=env).validate()
    print(f"OK: Python, {engine}, Compose, OpenSSL, curl and Development configuration.")
    if not shutil.which("node") or not (ROOT / "clients/WebClient/node_modules/vite").is_dir():
        print("For WebClient tests install Node.js 24 and run npm --prefix clients/WebClient ci.")


def isolated_environment():
    # Neither an exported project name nor a dev overlay may redirect cleanup.
    env = {k: v for k, v in os.environ.items() if not k.startswith(("COMPOSE_", "SCDC_"))}
    env["COMPOSE_DISABLE_ENV_FILE"] = "1"
    return env


def backend_tests(engine):
    env = isolated_environment()
    project = "scdc-backend-" + uuid.uuid4().hex[:12]
    file = ROOT / "tests/compose/compose.backend-test.yaml"
    command = [engine, "compose", "-p", project, "-f", str(file)]
    try:
        subprocess.run(command + ["run", "--rm", "-T", "--build", "backend"], cwd=ROOT, env=env, check=True)
    finally:
        subprocess.run(command + ["down", "--volumes", "--remove-orphans"], cwd=ROOT, env=env, check=True)


def community_preview(engine, action):
    env = isolated_environment()
    directory = Path(os.environ.get("SCDC_COMMUNITY_PREVIEW_SECRET_DIR",
                                    "~/.local/share/scdc/community-preview-secrets")).expanduser().resolve()
    env["SCDC_COMMUNITY_PREVIEW_SECRET_DIR"] = str(directory)
    command = [engine, "compose", "-p", "scdc-community-preview",
               "-f", str(ROOT / "ops/compose/compose.community-preview.yaml"), "--profile", "community-preview"]
    if action == "preview-up":
        subprocess.run([sys.executable, str(ROOT / "scripts/init_community_preview_secrets.py"),
                        str(directory), "--label-for-containers"], cwd=ROOT, env=env, check=True)
        command += ["up", "--build", "-d"]
    else:
        command += ["down"]
    subprocess.run(command, cwd=ROOT, env=env, check=True)
    if action == "preview-up":
        # Readiness intentionally stays 503 in preparation mode without the other APIs.
        check_http("http://127.0.0.1:5082/health/live")
        check_http("http://127.0.0.1:5082/health/database")


def main(arguments=None):
    arguments = sys.argv[1:] if arguments is None else arguments
    if not arguments or arguments[0] not in STANDALONE + DEVELOPMENT:
        print("Usage: python ops/compose.py <action> [Compose options]\n"
              "Development: " + ", ".join(DEVELOPMENT) + "\n"
              "Other actions: " + ", ".join(STANDALONE) + "\n"
              "Optional service: build chat-service | logs identity-service\n"
              "Set ENGINE=docker to use Docker instead of Podman.")
        return 0 if arguments and arguments[0] in ("--help", "-h", "help") else 2
    action = arguments[0]
    engine = os.environ.get("ENGINE", "podman")
    try:
        if action in STANDALONE and len(arguments) != 1:
            raise ValueError(f"{action} does not accept Development Compose overrides.")
        if action == "doctor":
            doctor(engine)
        elif action == "test":
            subprocess.run([sys.executable, str(ROOT / "scripts/test_gateway.py"),
                            "--engine", engine, "--gateway-grep", "Identity cookie"],
                           cwd=ROOT, check=True)
        elif action == "test-frontend":
            web = ROOT / "clients/WebClient"
            if not (web / "node_modules/vite").is_dir():
                raise RuntimeError("Install WebClient dependencies: npm --prefix clients/WebClient ci")
            subprocess.run(["node", "--experimental-vm-modules", "--test", "tests/*.test.js"], cwd=web, check=True)
        elif action == "test-backend":
            backend_tests(engine)
        elif action in ("preview-up", "preview-down"):
            community_preview(engine, action)
        else:
            # Keep the CLI workflow identical for Make, PowerShell and the shell wrappers.
            # Isolated runners can still call Stack.execute for individual steps.
            named_service = action in ("build", "logs") and len(arguments) > 1 and not arguments[1].startswith("-")
            stack = Stack(arguments[2:] if named_service else arguments[1:])
            if named_service:
                stack.environment["SERVICE"] = arguments[1]
            if action in ("setup", "up", "migrate", "build") and not (stack.rollback or stack.messaging_rollback):
                stack.execute("init")
            stack.execute(action)
            if action == "setup":
                stack.execute("check")
    except subprocess.CalledProcessError as error:
        print("Compose operation stopped (exit " + str(error.returncode) + ").", file=sys.stderr)
        return error.returncode if error.returncode > 0 else 1
    except (ValueError, RuntimeError, OSError) as error:
        print(str(error), file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
