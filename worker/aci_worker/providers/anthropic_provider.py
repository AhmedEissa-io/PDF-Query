from __future__ import annotations

import requests

from aci_worker.models import ProviderConfiguration
from aci_worker.providers.base import LlmProvider, ProviderError
from aci_worker.utils import extract_json_object


class AnthropicProvider(LlmProvider):
    def __init__(self, config: ProviderConfiguration):
        self._config = config

    def generate_json(self, model: str, system_prompt: str, user_prompt: str) -> dict:
        if not self._config.api_key:
            raise ProviderError("Anthropic API key is missing.")

        response = requests.post(
            f"{self._config.base_url.rstrip('/')}/messages",
            headers={
                "x-api-key": self._config.api_key,
                "anthropic-version": "2023-06-01",
                "content-type": "application/json",
            },
            json={
                "model": model or self._config.default_model,
                "max_tokens": 1200,
                "system": system_prompt,
                "messages": [{"role": "user", "content": user_prompt}],
            },
            timeout=120,
        )
        response.raise_for_status()
        payload = response.json()
        text = "".join(block.get("text", "") for block in payload.get("content", []))
        return extract_json_object(text)
