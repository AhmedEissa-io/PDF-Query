from __future__ import annotations

import requests
from requests import RequestException

from aci_worker.models import ProviderConfiguration
from aci_worker.providers.base import LlmProvider, ProviderError
from aci_worker.utils import extract_json_object


class OllamaProvider(LlmProvider):
    def __init__(self, config: ProviderConfiguration):
        self._config = config

    def generate_json(self, model: str, system_prompt: str, user_prompt: str) -> dict:
        preferred_model = (model or self._config.default_model or "llama3.2:latest").strip()
        payload = self._generate_json_with_model(preferred_model, system_prompt, user_prompt)
        if payload is not None:
            return payload

        fallback_model = self._discover_fallback_text_model(exclude_model=preferred_model)
        if fallback_model:
            payload = self._generate_json_with_model(fallback_model, system_prompt, user_prompt)
            if payload is not None:
                return payload

        raise ProviderError(
            f"Ollama model '{preferred_model}' is not available. Install it with `ollama pull {preferred_model}` "
            "or select an installed query model in Settings."
        )

    def embed_texts(self, model: str, texts: list[str]) -> list[list[float]]:
        if not texts:
            return []
        model_name = model or "mxbai-embed-large:latest"
        endpoint = f"{self._config.base_url.rstrip('/')}/api/embed"
        try:
            response = requests.post(endpoint, json={"model": model_name, "input": texts}, timeout=120)
        except RequestException as exc:
            raise ProviderError(f"Could not reach Ollama embed endpoint: {exc}") from exc

        if response.status_code == 404 and self._is_endpoint_missing(response):
            embeddings = []
            for text in texts:
                try:
                    single = requests.post(
                        f"{self._config.base_url.rstrip('/')}/api/embeddings",
                        json={"model": model_name, "prompt": text},
                        timeout=120,
                    )
                except RequestException as exc:
                    raise ProviderError(f"Could not reach Ollama legacy embedding endpoint: {exc}") from exc
                if single.status_code >= 400:
                    raise ProviderError(self._format_ollama_error(single, model_name))
                embeddings.append(single.json()["embedding"])
            return embeddings

        if response.status_code >= 400:
            raise ProviderError(self._format_ollama_error(response, model_name))
        payload = response.json()
        if "embeddings" in payload:
            return payload["embeddings"]
        raise ProviderError("Ollama embed response did not include embeddings.")

    def _generate_json_with_model(self, model_name: str, system_prompt: str, user_prompt: str) -> dict | None:
        try:
            response = requests.post(
                f"{self._config.base_url.rstrip('/')}/api/generate",
                json={
                    "model": model_name,
                    "system": system_prompt,
                    "prompt": user_prompt,
                    "stream": False,
                    "format": "json",
                    "options": {"temperature": 0},
                },
                timeout=120,
            )
        except RequestException as exc:
            raise ProviderError(f"Could not reach Ollama generate endpoint: {exc}") from exc

        if response.status_code == 404 and self._is_model_missing(response):
            return None
        if response.status_code >= 400:
            raise ProviderError(self._format_ollama_error(response, model_name))

        payload = response.json()
        if payload.get("error"):
            raise ProviderError(f"Ollama request failed for model '{model_name}': {payload.get('error')}")
        return extract_json_object(payload.get("response", "{}"))

    def _discover_fallback_text_model(self, exclude_model: str) -> str | None:
        try:
            response = requests.get(f"{self._config.base_url.rstrip('/')}/api/tags", timeout=30)
            response.raise_for_status()
            models_payload = response.json().get("models", [])
        except RequestException:
            return None

        for model_item in models_payload:
            model_name = str(model_item.get("name") or model_item.get("model") or "").strip()
            if not model_name or model_name == exclude_model:
                continue

            details = model_item.get("details") or {}
            family = str(details.get("family") or "").lower()
            if "embed" in model_name.lower() or family == "bert":
                continue
            return model_name

        return None

    @staticmethod
    def _is_endpoint_missing(response: requests.Response) -> bool:
        try:
            payload = response.json()
        except ValueError:
            return True

        error_text = str(payload.get("error", "")).lower()
        if "model" in error_text and "not found" in error_text:
            return False

        return "not found" in error_text or not error_text

    @staticmethod
    def _is_model_missing(response: requests.Response) -> bool:
        try:
            payload = response.json()
        except ValueError:
            return False

        error_text = str(payload.get("error", "")).lower()
        return "model" in error_text and "not found" in error_text

    @staticmethod
    def _format_ollama_error(response: requests.Response, model_name: str) -> str:
        try:
            payload = response.json()
            details = str(payload.get("error") or "").strip()
        except ValueError:
            details = response.text.strip()

        if not details:
            details = f"HTTP {response.status_code}"
        return f"Ollama request failed for model '{model_name}': {details}"
