import importlib
import os
import sys
import tempfile
import unittest
from pathlib import Path

from fastapi.testclient import TestClient


SERVICES_DIR = Path(__file__).resolve().parents[1] / "services"
sys.path.insert(0, str(SERVICES_DIR))

from vlm_proxy import parse_task_response  # noqa: E402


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

                analysis = client.post(
                    "/analyze",
                    headers={"X-AskShot-Token": "unit-test-token"},
                    json={
                        "image_base64": "",
                        "task_type": "translate",
                        "api_config": {"endpoint": "mock"},
                    },
                )
                self.assertEqual(200, analysis.status_code)
                self.assertIn("翻译模式", analysis.json()["summary"])
                self.assertEqual("translate", analysis.json()["requested_task"])
                self.assertEqual("translate", analysis.json()["effective_task"])
                self.assertIsNone(analysis.json()["notice"])

                invalid_task = client.post(
                    "/analyze",
                    headers={"X-AskShot-Token": "unit-test-token"},
                    json={"image_base64": "", "task_type": "unknown"},
                )
                self.assertEqual(422, invalid_task.status_code)

        for key in ("ASKSHOT_SERVICE_TOKEN", "ASKSHOT_INSTANCE_ID", "ASKSHOT_DATA_DIR"):
            os.environ.pop(key, None)

    def test_inapplicable_task_falls_back_without_exposing_marker(self):
        summary, effective_task, notice = parse_task_response(
            "[[FALLBACK:explain]]\n这是一张没有文字的风景图片。", "translate"
        )
        self.assertEqual("这是一张没有文字的风景图片。", summary)
        self.assertEqual("explain", effective_task)
        self.assertEqual("未发现适合翻译的文字，已改为解释。", notice)

        summary, effective_task, notice = parse_task_response(
            "请把 [[FALLBACK:explain]] 当普通文字保留。", "summarize"
        )
        self.assertIn("[[FALLBACK:explain]]", summary)
        self.assertEqual("summarize", effective_task)
        self.assertIsNone(notice)


if __name__ == "__main__":
    unittest.main()
