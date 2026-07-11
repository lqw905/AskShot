import importlib
import os
import sys
import tempfile
import unittest
from pathlib import Path

from fastapi.testclient import TestClient


SERVICES_DIR = Path(__file__).resolve().parents[1] / "services"
sys.path.insert(0, str(SERVICES_DIR))


class ServiceAuthenticationTests(unittest.TestCase):
    def test_health_requires_token_and_identifies_instance(self):
        with tempfile.TemporaryDirectory() as temp_dir:
            os.environ["ASKSHOT_SERVICE_TOKEN"] = "unit-test-token"
            os.environ["ASKSHOT_INSTANCE_ID"] = "unit-test-instance"
            os.environ["ASKSHOT_DATA_DIR"] = temp_dir
            sys.modules.pop("main", None)
            main = importlib.import_module("main")

            with TestClient(main.app) as client:
                self.assertEqual(401, client.get("/health").status_code)
                response = client.get(
                    "/health", headers={"X-AskShot-Token": "unit-test-token"}
                )
                self.assertEqual(200, response.status_code)
                self.assertEqual("askshot", response.json()["service"])
                self.assertEqual("unit-test-instance", response.json()["instance_id"])

        for key in ("ASKSHOT_SERVICE_TOKEN", "ASKSHOT_INSTANCE_ID", "ASKSHOT_DATA_DIR"):
            os.environ.pop(key, None)


if __name__ == "__main__":
    unittest.main()
