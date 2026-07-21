"""File-based history storage — zero dependencies, just JSON files."""

import json
import os
import tempfile
import uuid
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Optional


class HistoryStore:
    def __init__(self, data_dir: Path = Path("data"), retention_days: int | None = None):
        self.data_dir = data_dir
        self.history_dir = data_dir / "history"
        self.screenshots_dir = data_dir / "screenshots"
        self.favorites_file = data_dir / "favorites.json"

        # Ensure directories exist
        self.history_dir.mkdir(parents=True, exist_ok=True)
        self.screenshots_dir.mkdir(parents=True, exist_ok=True)
        if not self.favorites_file.exists():
            self.favorites_file.write_text("[]", encoding="utf-8")

        # 启动时清理过期历史记录
        if retention_days is None:
            retention_days = int(os.environ.get("ASKSHOT_RETENTION_DAYS", "30"))
        self._purge_old_records(retention_days)

    def _purge_old_records(self, retention_days: int):
        """删除超过保留天数的历史记录及关联截图。"""
        if retention_days <= 0:
            return
        cutoff = datetime.now(timezone.utc) - timedelta(days=retention_days)
        for f in self.history_dir.glob("*.json"):
            try:
                data = json.loads(f.read_text(encoding="utf-8"))
                ts_str = data.get("timestamp", "")
                if not ts_str:
                    continue
                # 兼容带时区和不带时区的时间戳
                try:
                    ts = datetime.fromisoformat(ts_str)
                except ValueError:
                    ts = datetime.strptime(ts_str, "%Y-%m-%dT%H:%M:%S")
                if ts.tzinfo is None:
                    ts = ts.replace(tzinfo=timezone.utc)
                if ts < cutoff:
                    # 删除关联截图
                    screenshot_path = data.get("screenshot_path")
                    if screenshot_path and Path(screenshot_path).exists():
                        Path(screenshot_path).unlink(missing_ok=True)
                    f.unlink()
            except (json.JSONDecodeError, OSError, ValueError):
                continue

    def save(
        self,
        ocr_text: str,
        analysis: str,
        user_question: str = "",
        screenshot_path: Optional[str] = None,
        image_hash: str = "",
        prompt_template_id: str = "",
        prompt_template_name: str = "",
        tags: Optional[list[str]] = None,
    ) -> str:
        """Save an analysis record. Returns the record ID."""
        ts = datetime.now(timezone.utc)
        hash_part = image_hash[:16] if image_hash else "nohash"
        record_id = (
            f"{ts.strftime('%Y-%m-%d_%H%M%S_%f')}_"
            f"{hash_part}_{uuid.uuid4().hex[:12]}"
        )

        record = {
            "id": record_id,
            "timestamp": ts.isoformat(),
            "ocr_text": ocr_text,
            "analysis": analysis,
            "user_question": user_question,
            "screenshot_path": screenshot_path,
            "prompt_template_id": prompt_template_id,
            "prompt_template_name": prompt_template_name,
            "tags": tags or [],
            "is_favorite": False,
        }

        file_path = self.history_dir / f"{record_id}.json"
        self._write_json_atomic(file_path, record)
        return record_id

    @staticmethod
    def _write_json_atomic(file_path: Path, data: object) -> None:
        """Write JSON without exposing partially-written records."""
        file_path.parent.mkdir(parents=True, exist_ok=True)
        fd, temp_name = tempfile.mkstemp(
            prefix=f".{file_path.name}.", suffix=".tmp", dir=file_path.parent
        )
        temp_path = Path(temp_name)
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as stream:
                json.dump(data, stream, ensure_ascii=False, indent=2)
                stream.flush()
                os.fsync(stream.fileno())
            os.replace(temp_path, file_path)
        finally:
            temp_path.unlink(missing_ok=True)

    def clear(self) -> int:
        """Delete history records and only screenshots explicitly referenced by them."""
        deleted = 0
        for file_path in self.history_dir.glob("*.json"):
            try:
                record = json.loads(file_path.read_text(encoding="utf-8"))
            except (json.JSONDecodeError, OSError):
                record = {}

            screenshot_path = record.get("screenshot_path")
            if screenshot_path:
                try:
                    Path(screenshot_path).unlink(missing_ok=True)
                except OSError:
                    pass

            try:
                file_path.unlink(missing_ok=True)
                deleted += 1
            except OSError:
                pass

        self._write_json_atomic(self.favorites_file, [])
        return deleted

    def get_recent(self, limit: int = 10, hours: int = 24) -> list[dict]:
        """Get the most recent records within the time window. hours=0 means no time limit."""
        cutoff = datetime.now(timezone.utc) - timedelta(hours=hours) if hours > 0 else None
        results = []

        files = sorted(
            self.history_dir.glob("*.json"),
            key=lambda f: f.stat().st_mtime,
            reverse=True,
        )

        for f in files:
            if len(results) >= limit:
                break
            if cutoff is not None:
                mtime = datetime.fromtimestamp(f.stat().st_mtime, tz=timezone.utc)
                if mtime < cutoff:
                    continue
            try:
                results.append(json.loads(f.read_text(encoding="utf-8")))
            except (json.JSONDecodeError, OSError):
                continue

        return results

    def search(self, query: str, limit: int = 10) -> list[dict]:
        """Keyword search across all history records."""
        keywords = query.lower().split()
        scored: list[tuple[int, dict]] = []

        for f in self.history_dir.glob("*.json"):
            try:
                data = json.loads(f.read_text(encoding="utf-8"))
            except (json.JSONDecodeError, OSError):
                continue

            text = (
                f"{data.get('ocr_text', '')} "
                f"{data.get('analysis', '')} "
                f"{data.get('user_question', '')}"
                f" {data.get('prompt_template_name', '')}"
            ).lower()

            score = sum(text.count(kw) for kw in keywords)
            if score > 0:
                scored.append((score, data))

        scored.sort(key=lambda x: x[0], reverse=True)
        return [item for _, item in scored[:limit]]

    def get_favorites(self) -> list[dict]:
        """Get all favorited records."""
        try:
            favs: list[str] = json.loads(self.favorites_file.read_text(encoding="utf-8"))
        except (json.JSONDecodeError, OSError):
            return []

        results = []
        for fid in favs:
            f = self.history_dir / f"{fid}.json"
            if f.exists():
                try:
                    results.append(json.loads(f.read_text(encoding="utf-8")))
                except (json.JSONDecodeError, OSError):
                    continue
        return results

    def toggle_favorite(self, record_id: str) -> bool:
        """Toggle favorite status. Returns the new status."""
        try:
            favs: list[str] = json.loads(self.favorites_file.read_text(encoding="utf-8"))
        except (json.JSONDecodeError, OSError):
            favs = []

        if record_id in favs:
            favs.remove(record_id)
            is_fav = False
        else:
            favs.append(record_id)
            is_fav = True

        self._write_json_atomic(self.favorites_file, favs)

        # Sync to the record file
        record_file = self.history_dir / f"{record_id}.json"
        if record_file.exists():
            try:
                record = json.loads(record_file.read_text(encoding="utf-8"))
                record["is_favorite"] = is_fav
                self._write_json_atomic(record_file, record)
            except (json.JSONDecodeError, OSError):
                pass

        return is_fav
