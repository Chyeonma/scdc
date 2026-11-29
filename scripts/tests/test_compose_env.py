"""Resolve owner-local environment files and deployment modes with Compose itself."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]


@unittest.skipUnless(shutil.which("docker"), "Docker Compose CLI is required to resolve configuration")
class ServiceEnvironmentTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.directory = Path(temporary.name)
        self.env_file = self.directory / "stack.env"
        self.env_file.write_text("")
        self.environment = {key: os.environ[key] for key in ("PATH", "HOME", "LANG") if key in os.environ}
        self.environment.update(
            COMMUNITY_OPERATION_KEY="Y29tcG9zZS10ZXN0LW9ubHkta2V5LWF0LWxlYXN0LTMyLWJ5dGVz",
            SCDC_COMMUNITY_ROLLBACK_IMAGE="example.invalid/verified-legacy:test",
            SCDC_EMAIL_SENDER="compose-check@example.invalid",
        )

    def resolve(self, *overlays, tools=False):
        command = ["docker", "compose", "--project-directory", str(ROOT), "--env-file", str(self.env_file),
                   "-f", str(ROOT / "compose.yaml")]
        for path in overlays:
            command += ["-f", str(ROOT / path)]
        if tools:
            command += ["--profile", "tools"]
        result = subprocess.run(command + ["config", "--format", "json"], env=self.environment,
                                text=True, capture_output=True, check=True)
        return json.loads(result.stdout)["services"]

    def test_owner_defaults_keep_authentication_database_and_key_generation_consistent(self):
        services = self.resolve("ops/compose/compose.prepare.yaml", tools=True)
        identity = services["identity-service"]["environment"]
        keys = services["identity-keygen"]["environment"]
        for key in ("Authentication__Jwt__Issuer", "Authentication__Jwt__Audience",
                    "Authentication__Jwt__PublicKeyDirectory", "Authentication__Jwt__KeyIds__0",
                    "Modules__Identity__PrivateKeyPath", "Modules__Identity__SigningKeyId"):
            self.assertEqual(identity[key], keys[key], key)
        for service in ("community-service", "chat-service"):
            environment = services[service]["environment"]
            self.assertEqual(environment["Authentication__Jwt__Issuer"], identity["Authentication__Jwt__Issuer"])
            self.assertEqual(environment["Authentication__Sessions__ReaderPasswordFile"], "/run/secrets/redis_reader_password")
        self.assertEqual(services["community-database-init"]["environment"],
                         services["community-cutover-gate"]["environment"])

    def test_dev_sample_email_and_rollback_layers_keep_their_overrides(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.sample.yaml",
                                "ops/compose/compose.email.yaml", "ops/compose/compose.community-rollback.yaml")
        identity = services["identity-service"]["environment"]
        self.assertEqual(identity["ASPNETCORE_ENVIRONMENT"], "Development")
        self.assertEqual(identity["Modules__Identity__Email__Enabled"], "true")
        self.assertEqual(identity["Modules__Identity__ExposeDevelopmentTokens"], "false")
        self.assertEqual(identity["InternalRpc__PeerOwners__chat-service__0"], "Community")
        self.assertEqual(identity["InternalRpc__PeerOwners__chat-service__1"], "Messaging")
        self.assertEqual(services["chat-service"]["environment"]["Hosting__CommunityEnabled"], "true")
        web = services["web-client"]["environment"]
        self.assertEqual(web["SCDC_SAMPLE_ENABLED"], "true")
        self.assertEqual(web["SCDC_HEALTH_UPSTREAM"], "sample-service:8080/health")
        self.assertEqual(web["SCDC_COMMUNITY_HEALTH_UPSTREAM"], "chat-service:8080/api/v1/health/access")
        self.assertNotIn("community-service", services)

    def test_stack_env_and_shell_interpolation_preserve_special_characters(self):
        self.env_file.write_text("MESSAGING_DB_PASSWORD=from-stack-file\n")
        services = self.resolve()
        self.assertIn("Password=from-stack-file", services["chat-service"]["environment"]["ConnectionStrings__Messaging"])
        self.environment["MESSAGING_DB_PASSWORD"] = "shell #$ sentinel"
        services = self.resolve()
        # `config` escapes literal dollars for its output to be reusable as Compose input.
        connection = services["chat-service"]["environment"]["ConnectionStrings__Messaging"].replace("$$", "$")
        self.assertIn("Password=shell #$ sentinel", connection)
        self.assertEqual(len(services), 9)

    def test_explicit_environment_override_has_precedence_over_env_files(self):
        override = self.directory / "override.yaml"
        override.write_text("services:\n  identity-service:\n    environment:\n      Modules__Identity__ExposeDevelopmentTokens: 'false'\n")
        services = self.resolve("compose.dev.yaml", override)
        self.assertEqual(services["identity-service"]["environment"]["Modules__Identity__ExposeDevelopmentTokens"], "false")

    def test_enabled_email_still_requires_a_sender(self):
        del self.environment["SCDC_EMAIL_SENDER"]
        with self.assertRaises(subprocess.CalledProcessError):
            self.resolve("ops/compose/compose.email.yaml")


if __name__ == "__main__":
    unittest.main()
