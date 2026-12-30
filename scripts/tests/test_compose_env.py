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
        self.environment = {
            key: os.environ[key]
            for key in ("PATH", "HOME", "LANG", "SystemRoot", "USERPROFILE", "ProgramFiles")
            if key in os.environ
        }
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

    def test_local_moderation_and_cloud_share_the_gateway_without_extra_host_ports(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.media-cloud.yaml",
                                "ops/compose/compose.media-cloud.dev.yaml", "ops/compose/compose.moderation.yaml",
                                "ops/compose/compose.moderation.local.yaml", "ops/compose/compose.moderation.media-local.yaml")
        web = services["web-client"]
        self.assertEqual(web["build"]["args"]["VITE_MEDIA_ENABLED"], "true")
        self.assertEqual(web["environment"]["SCDC_MEDIA_CONNECT_SOURCES"], "https://*.livekit.cloud wss://*.livekit.cloud")
        self.assertEqual([str(port["published"]) for port in web["ports"]], ["3001"])
        self.assertIn("media-service", web["depends_on"])
        self.assertFalse(services["media-service"].get("ports"))
        self.assertFalse(services["moderation"].get("ports"))
        chat = services["chat-service"]
        self.assertEqual(chat["environment"]["Moderation__Url"], "http://moderation:8091/")
        self.assertEqual(chat["depends_on"]["moderation"]["condition"], "service_healthy")
        self.assertIn("default", chat["networks"])
        self.assertIn("moderation-internal", chat["networks"])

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
        email_rings = {name: mount["source"] for name, service in services.items()
                       for mount in service.get("volumes", []) if mount.get("target") == "/app/email-keys"}
        self.assertEqual(email_rings, {"identity-service": "scdc-identity-email-keys"})

    def test_operator_permissions_are_opt_in_and_only_reach_identity(self):
        base = self.resolve()
        self.assertNotIn("Modules__Identity__Operator__Enabled", base["identity-service"]["environment"])
        policy = self.directory / "operator rights.env"
        policy.write_text("InternalRpc__AllowedPeers__2=identity-operator-test\n"
                          "Modules__Identity__Operator__Enabled=true\n"
                          "Modules__Identity__Operator__Environment=isolated-demo\n")
        self.environment["SCDC_IDENTITY_OPERATOR_ENV_FILE"] = str(policy)
        enabled = self.resolve("ops/compose/compose.identity-operator.yaml")
        self.assertEqual(set(base), set(enabled))
        identity = enabled["identity-service"]["environment"]
        self.assertEqual(identity["Modules__Identity__Operator__Enabled"], "true")
        self.assertEqual(identity["InternalRpc__AllowedPeers__2"], "identity-operator-test")
        for name, service in enabled.items():
            if name != "identity-service":
                self.assertFalse(any(key.startswith("Modules__Identity__Operator__") for key in service.get("environment", {})))

    def test_dev_sample_email_and_rollback_layers_keep_their_overrides(self):
        services = self.resolve("compose.dev.yaml", "ops/compose/compose.sample.yaml",
                                "ops/compose/compose.email.yaml", "ops/compose/compose.community-rollback.yaml")
        identity = services["identity-service"]["environment"]
        self.assertEqual(identity["ASPNETCORE_ENVIRONMENT"], "Development")
        self.assertEqual(identity["Modules__Identity__Email__Enabled"], "true")
        self.assertEqual(identity["Modules__Identity__ExposeDevelopmentTokens"], "false")
        self.assertEqual(identity["InternalRpc__PeerOwners__chat-service__0"], "Messaging")
        self.assertEqual(services["chat-service"]["environment"]["Hosting__CommunityEnabled"], "false")
        self.assertIn("Username=scdc_community;Password=", services["community-service"]["environment"]["ConnectionStrings__Community"])
        self.assertEqual(services["community-service"]["environment"]["ConnectionStrings__CommunityPasswordFile"], "")
        self.assertEqual(services["community-service"]["image"], self.environment["SCDC_COMMUNITY_ROLLBACK_IMAGE"])
        self.assertNotIn("build", services["community-service"])
        web = services["web-client"]["environment"]
        self.assertEqual(web["SCDC_SAMPLE_ENABLED"], "true")
        self.assertEqual(web["SCDC_COMMUNITY_UPSTREAM"], "community-service:8080")

    def test_stack_env_and_shell_interpolation_preserve_special_characters(self):
        self.env_file.write_text("MESSAGING_DB_PASSWORD=from-stack-file\n")
        services = self.resolve()
        self.assertEqual("from-stack-file", services["postgres"]["environment"]["MESSAGING_DB_PASSWORD"])
        self.environment["MESSAGING_DB_PASSWORD"] = "shell #$ sentinel"
        services = self.resolve()
        # `config` escapes literal dollars for its output to be reusable as Compose input.
        connection = services["postgres"]["environment"]["MESSAGING_DB_PASSWORD"].replace("$$", "$")
        self.assertEqual("shell #$ sentinel", connection)
        runtime = services["chat-service"]["environment"]
        self.assertIn("Database=scdc_messaging;Username=scdc_messaging_service", runtime["ConnectionStrings__Messaging"])
        self.assertNotIn("Password=", runtime["ConnectionStrings__Messaging"])
        self.assertEqual(runtime["ConnectionStrings__MessagingPasswordFile"], "/run/secrets/messaging_database_password")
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
