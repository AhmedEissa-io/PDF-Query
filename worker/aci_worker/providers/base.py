from __future__ import annotations

from abc import ABC, abstractmethod


class ProviderError(RuntimeError):
    pass


class LlmProvider(ABC):
    @abstractmethod
    def generate_json(self, model: str, system_prompt: str, user_prompt: str) -> dict:
        raise NotImplementedError

    def embed_texts(self, model: str, texts: list[str]) -> list[list[float]]:
        raise ProviderError("Embeddings are not supported for this provider.")
