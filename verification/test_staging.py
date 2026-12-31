"""Exercise the private deployment boundary without Docker or host credentials."""
import copy
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ops"))
import deploy_staging as stage


class Staging(unittest.TestCase):
    def test_only_pinned_test_installation_generation_and_owner_pass(self):
        ids = [str(stage.UUID(int=i)) for i in range(1, 4)]
        pinned = "|".join(ids)
        stage.check_identity(pinned, pinned)
        for invalid in ("", "t", pinned + "\n" + pinned, *[pinned.replace(i, str(stage.UUID(int=4))) for i in ids]):
            with self.assertRaises(ValueError):
                stage.check_identity(invalid, pinned)
        for malformed in ("", "||", "a|b|c", ids[0]):
            with self.assertRaises(ValueError):
                stage.check_identity(malformed, malformed)

    def test_only_inactive_dozzle_version_is_ignored(self):
        path = Path("docker-compose.prod.yml")
        def content(image, suffix=b""):
            raw = b"  dozzle:\n    image: " + image + b"\n    profiles: [monitoring]\n" + suffix
            with patch.object(Path, "read_bytes", return_value=raw):
                return stage.config_bytes(path)

        original = content(b"amir20/dozzle:v11.5.0")
        self.assertEqual(original, content(b"amir20/dozzle:v11.6.6"))
        self.assertNotEqual(original, content(b"amir20/dozzle:v12.0.0"))
        self.assertNotEqual(original, content(b"other/dozzle:v11.6.6"))
        self.assertNotEqual(original, content(b"amir20/dozzle:v11.6.6", b"    privileged: true\n"))

    def test_release(self):
        rev, config = "a" * 40, "b" * 64
        digests = ["sha256:" + digit * 64 for digit in "123"]
        line = " ".join([rev, config, *digests]) + "\n"
        actual, overlay = stage.release(line, config)
        self.assertEqual(actual, rev)
        for name, digest in zip(("api", "nginx", "backup"), digests):
            self.assertEqual(overlay["services"][name], {"image": f"ghcr.io/semblable/lingua-read-{name}@{digest}"})
        for invalid in [line.replace(config, "0" * 64), line.replace(digests[0], "latest"),
                        line.replace(rev, "main"), line.rstrip() + " db\n", line.replace("sha256:", "other/")]:
            with self.assertRaises(ValueError):
                stage.release(invalid, config)

    @patch.object(stage, "ROOT", Path(__file__).resolve().parent)
    def test_isolation(self):
        services = {k: {"pull_policy": "never", "volumes": [], "networks": {"default": {}}}
                    for k in ("api", "backup", "db", "nginx")}
        services["api"]["networks"]["outbound"] = {}
        services["nginx"]["networks"]["web"] = {}
        services["nginx"]["ports"] = [{"host_ip": "0.0.0.0", "target": 9443, "published": "443", "protocol": "tcp"}]
        services["nginx"]["volumes"] = [{"type": "bind", "source": str(stage.ROOT / "staging-public.conf"),
                                         "target": "/etc/nginx/nginx.conf", "read_only": True}]
        services["api"]["environment"] = {"NewsFeeds__Disabled": "true", "Discord__Enabled": "false",
                                          "ExternalWrites__Disabled": "true", "Mail__Host": ""}
        services["backup"]["environment"] = {"DOCKER_HOST": "unix:///nonexistent/socket"}
        networks = {"default": {"name": stage.PROJECT + "_default", "internal": True},
                    "web": {"name": stage.PROJECT + "_web", "driver": "bridge"},
                    "outbound": {"name": stage.PROJECT + "_outbound", "driver": "bridge"}}
        cfg = {"name": stage.PROJECT, "networks": networks, "services": services}
        stage.check_config(cfg)
        for field, value in [("target", 8443), ("published", "80"), ("protocol", "udp")]:
            unsafe = copy.deepcopy(cfg)
            unsafe["services"]["nginx"]["ports"][0][field] = value
            with self.assertRaises(ValueError):
                stage.check_config(unsafe)
        for name in services:
            unsafe = copy.deepcopy(cfg)
            unsafe["services"][name]["networks"] = {"default"} if name == "api" else {"default", "outbound"}
            with self.assertRaises(ValueError):
                stage.check_config(unsafe)
        for change in ({"internal": True}, {"external": True}, {"name": "other"}, {"driver": "host"}):
            unsafe = copy.deepcopy(cfg)
            unsafe["networks"]["outbound"].update(change)
            with self.assertRaises(ValueError):
                stage.check_config(unsafe)
        for service, override in [("nginx", {"ports": [443]}), ("api", {"ports": [5000]}),
                                  ("api", {"privileged": True}),
                                  ("backup", {"volumes": [{"type": "bind", "source": "/var/run/docker.sock",
                                                           "read_only": True}]})]:
            unsafe = copy.deepcopy(cfg)
            unsafe["services"][service].update(override)
            with self.assertRaises(ValueError):
                stage.check_config(unsafe)
        cfg["networks"]["default"]["internal"] = False
        with self.assertRaises(ValueError):
            stage.check_config(cfg)


if __name__ == "__main__":
    unittest.main()
