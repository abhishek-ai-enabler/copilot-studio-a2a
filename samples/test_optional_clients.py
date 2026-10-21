"""Optional SDK import/contract checks; networking is forbidden for the entire fixture."""

import asyncio
import importlib
import os
from types import SimpleNamespace
import unittest
from unittest.mock import patch


class OptionalClientTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        environment = patch.dict(os.environ, {
            "A2A_BEARER_TOKEN": "offline-placeholder",
            "GOOGLE_API_KEY": "offline-placeholder",
            "A2A_BASE_URL": "http://localhost:5173",
        })
        environment.start()
        cls.addClassCleanup(environment.stop)
        network = patch("socket.socket.connect", side_effect=RuntimeError("Networking is disabled in optional-client tests"))
        network.start()
        cls.addClassCleanup(network.stop)
        cls.adk = importlib.import_module("samples.google_adk_client.client")
        cls.foundry = importlib.import_module("samples.azure_foundry_sdk.client")
        cls.addClassCleanup(lambda: asyncio.run(cls.adk.http_client.aclose()))

    def test_adk_configuration_and_credential_origin(self):
        import httpx

        async def verify():
            request = httpx.Request("POST", "http://localhost:5173/a2a/copilot-studio")
            await self.adk.authorize_request(request)
            self.assertEqual("Bearer offline-placeholder", request.headers["Authorization"])
            with self.assertRaises(ValueError):
                await self.adk.authorize_request(httpx.Request("GET", "https://untrusted.invalid/card"))

        asyncio.run(verify())
        self.assertIs(self.adk.remote, self.adk.root_agent.sub_agents[0])

    def test_foundry_uses_ga_a2a_tool(self):
        captured = {}

        def create_version(**kwargs):
            captured.update(kwargs)
            return SimpleNamespace(version="offline-test")

        project = SimpleNamespace(
            connections=SimpleNamespace(get=lambda name: SimpleNamespace(id="offline-connection-id")),
            agents=SimpleNamespace(create_version=create_version),
        )
        self.foundry.create_agent(project, "offline", "offline-agent", "offline-model", "test instructions")
        tool = captured["definition"].tools[0]
        self.assertEqual("a2a", tool.type)
        self.assertEqual("offline-connection-id", tool.project_connection_id)


if __name__ == "__main__":
    unittest.main()
