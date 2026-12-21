from __future__ import annotations

from typing import Any

from pydantic import BaseModel, ConfigDict, Field


VOICE_TELEMETRY_SCHEMA_VERSION = "1.2"


def to_camel(value: str) -> str:
    first, *rest = value.split("_")
    return first + "".join(part[:1].upper() + part[1:] for part in rest)


class ContractModel(BaseModel):
    model_config = ConfigDict(alias_generator=to_camel, populate_by_name=True, extra="forbid")


class RaceContext(ContractModel):
    session_type: str
    session_phase: str
    track_name: str
    track_config_name: str
    current_lap: int
    laps_remaining: int | None = None
    time_remaining_seconds: float | None = None
    overall_position: int | None = None
    class_position: int | None = None
    player_class: str
    on_pit_road: bool
    data_age_ms: float = Field(ge=0)


class ToolResult(ContractModel):
    tool_name: str
    fields: dict[str, Any]
    confidence: float = Field(ge=0, le=1)
    warnings: list[str]


class AllowedNumber(ContractModel):
    id: str
    value: float
    unit: str
    display: str
    accepted_forms: list[str]


class VoiceToolBundle(ContractModel):
    intent: str
    pace_mode: str | None = None
    tool_result: ToolResult
    allowed_numbers: list[AllowedNumber]


class ConversationTurn(ContractModel):
    topic: str
    previous_intent: str
    previous_tool_name: str
    suggested_tool_key: str
    target_car_index: int | None = None
    target_reference: str | None = None
    requested_metrics: list[str] | None = None


class VoiceQueryTelemetry(ContractModel):
    schema_version: str
    request_id: str = Field(min_length=8, max_length=80, pattern=r"^[A-Za-z0-9._-]+$")
    language: str
    snapshot_timestamp_utc: str
    race_context: RaceContext
    tools: dict[str, VoiceToolBundle]
    conversation_context: list[ConversationTurn] = Field(default_factory=list, max_length=3)

    def ensure_supported(self) -> None:
        if self.schema_version not in {"1.1", VOICE_TELEMETRY_SCHEMA_VERSION}:
            raise ValueError(f"Unsupported telemetry schema {self.schema_version}")
        if not self.tools:
            raise ValueError("No local tool results were supplied")


class PipelineResult(BaseModel):
    request_id: str
    transcript: str
    engineer_text: str
    reply_wav_path: str
    timings_ms: dict[str, float]
