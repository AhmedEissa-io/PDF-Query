from __future__ import annotations

from aci_worker.models import ProviderBag
from aci_worker.providers.anthropic_provider import AnthropicProvider
from aci_worker.providers.base import LlmProvider, ProviderError
from aci_worker.providers.ollama_provider import OllamaProvider
from aci_worker.providers.openai_provider import OpenAiProvider


def create_provider(provider_name: str, providers: ProviderBag) -> LlmProvider:
    key = (provider_name or "ollama").strip().lower()
    if key == "openai":
        return OpenAiProvider(providers.openai)
    if key == "anthropic":
        return AnthropicProvider(providers.anthropic)
    if key == "ollama":
        return OllamaProvider(providers.ollama)
    raise ProviderError(f"Unknown provider '{provider_name}'.")
