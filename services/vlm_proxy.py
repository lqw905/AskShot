"""VLM proxy - sends screenshot directly to user-configured OpenAI-compatible API."""

import re

import httpx

from models import ApiConfig, AnalyzeResponse

SYSTEM_PROMPT = """你是一个截图文字解释器。用户通常框选的是一小段不理解的文字，目的是立刻知道它是什么意思并理解相关知识。

回答策略：
1. 先判断截图里有没有可读文字。有文字时，只围绕文字解释，不要描述界面、窗口、颜色、按钮位置等无关信息。
2. 如果文字清晰，直接解释它的含义就好。
3. 再补充必要背景：它出现在什么语境、为什么会这样、用户应该怎么理解。
4. 如果是错误、警告、配置项、按钮、代码、英文术语或文档句子，重点解释含义和下一步该怎么做。
5. 如果截图里没有明显可读文字，才简短描述图片内容。
6. 不要臆造看不清的文字；看不清时明确说"这部分看不清"。

以下短语严禁出现在回复中（一个都不要用）：
- ❌ 这句话的意思是、该词表示、即：、也就是说
- ❌ 总结：、小结：、总之、综上、总的来说
- ❌ 记住、需要注意的是、值得注意的是
- ❌ 截图展示了、如图所示、上图显示

输出要求：
- 使用中文，简洁准确，3 到 6 行。
- 不要使用 Markdown 格式（**、###、* 等符号）。
- 不要用"记住"来引导记忆口诀或任何内容。"""

FOLLOWUP_SYSTEM_PROMPT = """你是一个截图问答助手。用户针对刚才看过的截图继续提问，请用简洁、准确的中文直接回答他的问题。不要在开头重复或复述用户的问题，直接给出答案。不要重复解释整张截图，聚焦问题本身。不要使用 Markdown。"""

DEFAULT_FIRST_QUESTION = "请只解释截图中文字的含义，帮助我理解；如果没有文字，再简短描述图片内容。不要使用 Markdown 符号。"

TASK_PROMPTS = {
    "explain": DEFAULT_FIRST_QUESTION,
    "translate": "先判断截图中是否存在清晰、可读且需要翻译的非中文文字。如果不存在，第一行只输出 [[FALLBACK:explain]]，随后直接解释图片内容；不要强行翻译或编造文字。如果适用，翻译成中文并保留专有名词、数字、代码和原有含义。不要使用 Markdown。",
    "summarize": "先判断截图是否包含文档、对话、图表或其他信息密集内容。如果不适合总结，第一行只输出 [[FALLBACK:explain]]，随后直接解释图片内容；不要硬凑总结。如果适用，提炼核心信息，只保留重点、结论和必要背景。不要使用 Markdown。",
    "code": "先判断截图中是否存在可识别的代码或命令。如果不存在，第一行只输出 [[FALLBACK:explain]]，随后直接解释图片内容；不要臆造代码。如果适用，提取代码或命令，尽量保持原始换行和缩进，并简要说明作用。不要使用 Markdown 代码围栏。",
    "error": "先判断截图中是否存在错误、警告或失败状态。如果不存在，第一行只输出 [[FALLBACK:explain]]，随后直接解释图片内容；不要虚构故障。如果适用，指出问题含义、最可能原因，并给出优先级明确的修复方法。不要使用 Markdown。",
    "steps": "先判断截图内容是否包含流程、教程、操作要求或可执行任务。如果不适合整理步骤，第一行只输出 [[FALLBACK:explain]]，随后直接解释图片内容；不要编造步骤。如果适用，整理成清晰、可执行的必要步骤。不要使用 Markdown。",
}

TASK_FALLBACK_NOTICES = {
    "translate": "未发现适合翻译的文字，已改为解释。",
    "summarize": "截图内容不适合总结，已改为解释。",
    "code": "未发现可识别的代码，已改为解释。",
    "error": "未发现明确的错误或警告，已改为解释。",
    "steps": "截图内容不适合整理步骤，已改为解释。",
}

FALLBACK_PATTERN = re.compile(
    r"^\s*\[\[FALLBACK:explain\]\]\s*",
    flags=re.IGNORECASE,
)

TASK_SYSTEM_PROMPT = """你是一个截图任务助手。严格根据用户指定的任务处理截图内容，不要描述无关的界面布局、颜色或按钮位置。优先依据截图中可见的信息；看不清或信息不足时明确说明，不要臆造。使用简洁准确的中文，不使用 Markdown 标题、加粗或代码围栏。

如果任务不适用于截图，必须把内部标记 [[FALLBACK:explain]] 单独放在回复第一行，然后直接解释截图；适用时绝对不要输出这个标记。不要向用户解释该内部标记。"""

MOCK_RESPONSES = {
    "explain": "解释模式：当前未配置视觉模型 API。请在控制台完成配置后重新截图。",
    "translate": "翻译模式：当前未配置视觉模型 API。配置后会把截图主要文字翻译成中文。",
    "summarize": "总结模式：当前未配置视觉模型 API。配置后会提炼截图中的重点信息。",
    "code": "代码模式：当前未配置视觉模型 API。配置后会提取并解释截图中的代码。",
    "error": "报错模式：当前未配置视觉模型 API。配置后会分析原因并给出修复方法。",
    "steps": "步骤模式：当前未配置视觉模型 API。配置后会整理可执行的操作步骤。",
}


class VlmProxy:
    def __init__(self) -> None:
        self._client = httpx.AsyncClient()

    async def close(self) -> None:
        await self._client.aclose()

    async def test_connection(self, api_config: ApiConfig) -> tuple[bool, str]:
        endpoint = (api_config.endpoint or "").strip().rstrip("/")
        if not endpoint or endpoint == "mock":
            return False, "未配置 API 地址，当前会进入 Mock 模式。"

        try:
            headers = {}
            if api_config.api_key:
                headers["Authorization"] = f"Bearer {api_config.api_key}"

            resp = await self._client.get(f"{endpoint}/models", headers=headers, timeout=10)
            if resp.status_code == 200:
                return True, "LLM API 连接正常。"
            if resp.status_code in (401, 403):
                return False, "API 地址可访问，但 API Key 未授权或权限不足。"
            if resp.status_code == 404:
                return False, "API 地址可访问，但 /models 不存在；请确认地址是否应包含 /v1。"
            return False, f"API 返回 HTTP {resp.status_code}: {resp.text[:200]}"
        except httpx.ConnectError:
            return False, "无法连接到 API 地址，请检查服务是否启动、地址和端口是否正确。"
        except httpx.TimeoutException:
            return False, "连接 API 超时，请检查网络或本地模型服务状态。"
        except Exception as ex:
            return False, f"连接测试失败: {ex}"

    async def analyze(
        self,
        image_base64: str,
        user_question: str | None,
        previous_answer: str | None,
        task_type: str,
        api_config: ApiConfig,
    ) -> AnalyzeResponse:
        if not api_config.endpoint or api_config.endpoint == "mock":
            return AnalyzeResponse(
                summary=MOCK_RESPONSES.get(task_type, MOCK_RESPONSES["explain"]),
                requested_task=task_type,
                effective_task=task_type,
            )

        image_item = {
            "type": "image_url",
            "image_url": {"url": f"data:image/png;base64,{image_base64}"},
        }

        is_followup = bool(previous_answer)
        task_prompt = TASK_PROMPTS.get(task_type, DEFAULT_FIRST_QUESTION)
        if is_followup:
            sys_prompt = FOLLOWUP_SYSTEM_PROMPT
        elif task_type == "explain":
            sys_prompt = SYSTEM_PROMPT
        else:
            sys_prompt = TASK_SYSTEM_PROMPT

        if is_followup:
            first_text = task_prompt
            messages = [
                {"role": "system", "content": sys_prompt},
                {
                    "role": "user",
                    "content": [image_item, {"type": "text", "text": first_text}],
                },
                {"role": "assistant", "content": previous_answer or ""},
                {
                    "role": "user",
                    "content": [
                        {"type": "text", "text": user_question or "继续提问"},
                    ],
                },
            ]
        else:
            first_text = user_question or task_prompt
            messages = [
                {"role": "system", "content": sys_prompt},
                {
                    "role": "user",
                    "content": [image_item, {"type": "text", "text": first_text}],
                },
            ]

        headers = {"Content-Type": "application/json"}
        if api_config.api_key:
            headers["Authorization"] = f"Bearer {api_config.api_key}"

        try:
            resp = await self._client.post(
                f"{api_config.endpoint.rstrip('/')}/chat/completions",
                headers=headers,
                json={
                    "model": api_config.model,
                    "messages": messages,
                    "temperature": api_config.temperature,
                    "max_tokens": api_config.max_tokens,
                },
                timeout=60,
            )
            resp.raise_for_status()
            data = resp.json()

            summary, effective_task, notice = parse_task_response(
                data["choices"][0]["message"]["content"], task_type
            )
            return AnalyzeResponse(
                summary=summary,
                requested_task=task_type,
                effective_task=effective_task,
                notice=notice,
            )
        except httpx.HTTPStatusError as ex:
            raise Exception(f"API Error {ex.response.status_code}: {ex.response.text[:300]}")
        except Exception as ex:
            import traceback
            raise Exception(f"VLM request failed: {ex}\n{traceback.format_exc()}")


def parse_task_response(text: str, requested_task: str) -> tuple[str, str, str | None]:
    """Parse the model's lightweight task fallback marker without another VLM call."""
    match = FALLBACK_PATTERN.search(text or "")
    effective_task = "explain" if match else requested_task
    notice = TASK_FALLBACK_NOTICES.get(requested_task) if match else None
    without_marker = FALLBACK_PATTERN.sub("", text or "", count=1)
    return clean_response_text(without_marker), effective_task, notice


def clean_response_text(text: str) -> str:
    if not text:
        return ""

    cleaned = text.replace("\r\n", "\n").replace("\r", "\n")
    cleaned = re.sub(r"```[a-zA-Z0-9_-]*\n?", "", cleaned)
    cleaned = cleaned.replace("```", "")
    cleaned = re.sub(r"(?m)^\s{0,3}#{1,6}\s*", "", cleaned)
    cleaned = re.sub(r"\*\*([^*\n]+)\*\*", r"\1", cleaned)
    cleaned = re.sub(r"__([^_\n]+)__", r"\1", cleaned)
    cleaned = re.sub(r"(?<!\*)\*([^*\n]+)\*(?!\*)", r"\1", cleaned)
    cleaned = re.sub(r"(?m)^\s*[*+-]\s+", "• ", cleaned)
    cleaned = re.sub(r"(?m)^\s*[-*_]{3,}\s*$", "", cleaned)
    cleaned = re.sub(r"[ \t]+\n", "\n", cleaned)
    cleaned = re.sub(r"\n{3,}", "\n\n", cleaned)

    # 去除模型回复中常见但生硬的模板化表达
    cleaned = re.sub(
        r"(这句话的意思是|该词表示|即：|也就是说，|"
        r"^总结[：:].*(\n|$)|^小结[：:].*(\n|$)|^总之[，,].*(\n|$)|^综上[，,].*(\n|$)|"
        r"记住\S*[：:]|需要注意的是|值得注意的?是)",
        "", cleaned, flags=re.MULTILINE)
    cleaned = re.sub(r"\n{3,}", "\n\n", cleaned)  # 再次合并空行

    return cleaned.strip()
