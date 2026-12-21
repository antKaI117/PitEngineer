import unittest

from pydantic import ValidationError
from voice_server.contracts import ConversationTurn, VoiceQueryTelemetry


class ContractVersionTests(unittest.TestCase):
    def payload(self, version):
        return dict(schemaVersion=version, requestId="test-context", language="en",
                    snapshotTimestampUtc="2026-10-15T00:00:00Z",
                    raceContext=dict(sessionType="Race", sessionPhase="Racing", trackName="Fixture",
                                     trackConfigName="", currentLap=3, playerClass="GT3",
                                     onPitRoad=False, dataAgeMs=0),
                    tools={"fuel": dict(intent="FuelStatus", toolResult=dict(toolName="get_fuel_status",
                                                                           fields={}, confidence=1, warnings=[]),
                                        allowedNumbers=[])})

    def test_current_and_previous_versions(self):
        for version in ("1.1", "1.2"):
            VoiceQueryTelemetry.model_validate(self.payload(version)).ensure_supported()
        with self.assertRaises(ValueError):
            VoiceQueryTelemetry.model_validate(self.payload("9.9")).ensure_supported()

    def test_topic_metrics_are_accepted_but_stored_values_are_not(self):
        data = dict(topic="class_field_car", previousIntent="ClassFieldQuery",
                    previousToolName="query_class_cars", suggestedToolKey="class_field",
                    targetCarIndex=2, requestedMetrics=["last_lap", "class_position"])
        self.assertEqual(["last_lap", "class_position"], ConversationTurn.model_validate(data).requested_metrics)
        with self.assertRaises(ValidationError):
            ConversationTurn.model_validate(dict(data, lastLapSeconds=96.2))
