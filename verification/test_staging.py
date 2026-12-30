"""Exercise the private deployment boundary without Docker or host credentials."""
import copy
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ops"))
import deploy_staging as stage


class Staging(unittest.TestCase):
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

    def test_isolation(self):
        services = {k: {"pull_policy": "never", "volumes": []} for k in ("api", "backup", "db", "nginx")}
        services["api"]["environment"] = {"NewsFeeds__Disabled": "true", "Discord__Enabled": "false", "Mail__Host": ""}
        services["backup"]["environment"] = {"DOCKER_HOST": "unix:///nonexistent/socket"}
        cfg = {"name": stage.PROJECT, "networks": {"default": {"internal": True}}, "services": services}
        stage.check_config(cfg)
        for service, override in [("nginx", {"ports": [443]}), ("api", {"privileged": True}),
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
