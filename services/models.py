"""Pydantic models for AskShot inference service."""

from typing import Literal

from pydantic import BaseModel


AnalysisTask = Literal["explain", "translate", "summarize", "code", "error", "steps"]


class ApiConfig(BaseModel):
    endpoint: str = "http://localhost:8080/v1"
    api_key: str = ""
    model: str = "qwen3-vl-flash"
    temperature: float = 0.7
    max_tokens: int = 2048


class AnalyzeRequest(BaseModel):
    image_base64: str
    user_question: str | None = None
    previous_answer: str | None = None
    task_type: AnalysisTask = "explain"
    api_config: ApiConfig | None = None


class ApiTestRequest(BaseModel):
    api_config: ApiConfig


class ApiTestResponse(BaseModel):
    ok: bool
    message: str


class AnalyzeResponse(BaseModel):
    summary: str
    requested_task: AnalysisTask = "explain"
    effective_task: AnalysisTask = "explain"
    notice: str | None = None


class HealthResponse(BaseModel):
    status: str
    service: str = "askshot"
    instance_id: str = ""


class HistoryItem(BaseModel):
    analysis: str = ""
    user_question: str = ""
    screenshot_path: str | None = None
    image_hash: str = ""
    task_type: AnalysisTask = "explain"
    requested_task: AnalysisTask | None = None
    tags: list[str] = []


class SearchRequest(BaseModel):
    query: str
    limit: int = 10
