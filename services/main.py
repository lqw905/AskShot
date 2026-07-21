"""AskShot inference service — single FastAPI process (:8900)

VLM proxy (screenshot → LLM directly, no OCR) + file-based history.
No database, no Docker, no OCR engine. Just Python.
"""

from contextlib import asynccontextmanager
import hmac
import os
from pathlib import Path
import sys

SERVICE_DIR = Path(__file__).resolve().parent
if str(SERVICE_DIR) not in sys.path:
    sys.path.insert(0, str(SERVICE_DIR))

from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import JSONResponse
import uvicorn

from models import (
    AnalyzeRequest, AnalyzeResponse,
    HistoryItem, SearchRequest,
    HealthResponse, ApiConfig, ApiTestRequest, ApiTestResponse,
)
from vlm_proxy import VlmProxy
from history import HistoryStore

vlm_proxy: VlmProxy | None = None
history_store: HistoryStore | None = None
SERVICE_TOKEN = os.environ.get("ASKSHOT_SERVICE_TOKEN", "")
SERVICE_INSTANCE_ID = os.environ.get("ASKSHOT_INSTANCE_ID", "development")


@asynccontextmanager
async def lifespan(app: FastAPI):
    global vlm_proxy, history_store

    print("[AskShot] Starting...")
    vlm_proxy = VlmProxy()
    history_store = HistoryStore(
        data_dir=Path(os.environ.get("ASKSHOT_DATA_DIR", "data")),
        retention_days=int(os.environ.get("ASKSHOT_RETENTION_DAYS", "30")),
    )
    port = int(os.environ.get("ASKSHOT_PORT", "8900"))
    print(f"[AskShot] Ready on :{port}")

    try:
        yield
    finally:
        print("[AskShot] Shutting down...")
        await vlm_proxy.close()


app = FastAPI(title="AskShot", lifespan=lifespan)


@app.middleware("http")
async def authenticate_local_client(request: Request, call_next):
    if SERVICE_TOKEN:
        supplied = request.headers.get("X-AskShot-Token", "")
        if not hmac.compare_digest(supplied, SERVICE_TOKEN):
            return JSONResponse(
                status_code=401,
                content={"detail": "Invalid AskShot service token"},
            )
    return await call_next(request)


@app.get("/health", response_model=HealthResponse)
async def health():
    return HealthResponse(status="ok", instance_id=SERVICE_INSTANCE_ID)


@app.post("/analyze", response_model=AnalyzeResponse)
async def analyze(request: AnalyzeRequest):
    """Send screenshot to VLM, return analysis."""
    if not vlm_proxy:
        raise HTTPException(503, "VLM proxy not available")
    try:
        return await vlm_proxy.analyze(
            image_base64=request.image_base64,
            user_question=request.user_question,
            previous_answer=request.previous_answer,
            system_prompt=request.system_prompt,
            api_config=request.api_config or ApiConfig(),
        )
    except Exception as ex:
        raise HTTPException(502, str(ex)) from ex


@app.post("/config/test", response_model=ApiTestResponse)
async def test_config(request: ApiTestRequest):
    """Check the configured OpenAI-compatible API endpoint."""
    if not vlm_proxy:
        raise HTTPException(503, "VLM proxy not available")
    ok, message = await vlm_proxy.test_connection(request.api_config)
    return ApiTestResponse(ok=ok, message=message)


@app.post("/history/save")
async def save_history(item: HistoryItem):
    """Save analysis result to JSON file."""
    if not history_store:
        raise HTTPException(503, "History store not available")
    record_id = history_store.save(
        ocr_text="",  # no OCR text — VLM sees the image directly
        analysis=item.analysis,
        user_question=item.user_question,
        screenshot_path=item.screenshot_path,
        image_hash=item.image_hash,
        prompt_template_id=item.prompt_template_id,
        prompt_template_name=item.prompt_template_name,
        tags=item.tags,
    )
    return {"id": record_id, "status": "ok"}


@app.get("/history/recent")
async def get_recent(limit: int = 10, hours: int = 24):
    if not history_store:
        raise HTTPException(503)
    return {"results": history_store.get_recent(limit=limit, hours=hours)}


@app.post("/history/search")
async def search_history(request: SearchRequest):
    if not history_store:
        raise HTTPException(503)
    return {"results": history_store.search(request.query, request.limit)}


@app.post("/history/clear")
async def clear_history():
    if not history_store:
        raise HTTPException(503)
    return {"deleted": history_store.clear(), "status": "ok"}


@app.post("/history/favorite/{record_id}")
async def toggle_favorite(record_id: str):
    if not history_store:
        raise HTTPException(503)
    is_fav = history_store.toggle_favorite(record_id)
    return {"id": record_id, "is_favorite": is_fav}


@app.get("/history/favorites")
async def get_favorites():
    if not history_store:
        raise HTTPException(503)
    return {"results": history_store.get_favorites()}


if __name__ == "__main__":
    port = int(os.environ.get("ASKSHOT_PORT", "8900"))
    uvicorn.run(app, host="127.0.0.1", port=port)
