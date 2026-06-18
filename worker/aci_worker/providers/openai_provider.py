from __future__ import annotations

import requests

from aci_worker.models import ProviderConfiguration
from aci_worker.providers.base import LlmProvider, ProviderError
from aci_worker.utils import extract_json_object


class OpenAiProvider(LlmProvider):
    def __init__(self, config: ProviderConfiguration):
        self._config = config

    def generate_json(self, model: str, system_prompt: str, user_prompt: str) -> dict:
        if not self._config.api_key:
            raise ProviderError("OpenAI API key is missing.")

        response = requests.post(
            f"{self._config.base_url.rstrip('/')}/chat/completions",
            headers={
                "Authorization": f"Bearer {self._config.api_key}",
                "Content-Type": "application/json",
            },
            json={
                "model": model or self._config.default_model,
                "temperature": 0,
                "response_format": {"type": "json_object"},
                "messages": [
                    {"role": "system", "content": system_prompt},
                    {"role": "user", "content": user_prompt},
                ],
            },
            timeout=120,
        )
        response.raise_for_status()
        payload = response.json()
        content = payload["choices"][0]["message"]["content"]
        return extract_json_object(content)
