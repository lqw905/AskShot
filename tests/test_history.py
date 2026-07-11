import json
import sys
import tempfile
import unittest
from pathlib import Path


SERVICES_DIR = Path(__file__).resolve().parents[1] / "services"
sys.path.insert(0, str(SERVICES_DIR))

from history import HistoryStore  # noqa: E402


class HistoryStoreTests(unittest.TestCase):
    def test_same_image_saved_twice_gets_unique_records(self):
        with tempfile.TemporaryDirectory() as temp_dir:
            store = HistoryStore(Path(temp_dir), retention_days=0)

            first = store.save(
                "",
                "first",
                image_hash="abc123",
                task_type="explain",
                requested_task="translate",
            )
            second = store.save("", "second", image_hash="abc123")

            self.assertNotEqual(first, second)
            records = list(store.history_dir.glob("*.json"))
            self.assertEqual(2, len(records))
            self.assertEqual(
                {"first", "second"},
                {json.loads(path.read_text(encoding="utf-8"))["analysis"] for path in records},
            )
            translated = next(
                json.loads(path.read_text(encoding="utf-8"))
                for path in records
                if json.loads(path.read_text(encoding="utf-8"))["analysis"] == "first"
            )
            self.assertEqual("explain", translated["task_type"])
            self.assertEqual("translate", translated["requested_task"])

    def test_clear_removes_only_recorded_screenshots(self):
        with tempfile.TemporaryDirectory() as temp_dir:
            root = Path(temp_dir)
            screenshots = root / "user-pictures"
            screenshots.mkdir()
            recorded = screenshots / "askshot.png"
            unrelated = screenshots / "family-photo.png"
            recorded.write_bytes(b"askshot")
            unrelated.write_bytes(b"keep")

            store = HistoryStore(root / "data", retention_days=0)
            record_id = store.save("", "analysis", screenshot_path=str(recorded))
            store.toggle_favorite(record_id)

            self.assertEqual(1, store.clear())
            self.assertFalse(recorded.exists())
            self.assertTrue(unrelated.exists())
            self.assertEqual([], list(store.history_dir.glob("*.json")))
            self.assertEqual([], json.loads(store.favorites_file.read_text(encoding="utf-8")))


if __name__ == "__main__":
    unittest.main()
