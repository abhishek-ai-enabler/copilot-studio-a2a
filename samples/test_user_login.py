"""Offline checks for the optional MSAL user sign-in boundary."""

import sys
import unittest
from unittest.mock import MagicMock, patch

from samples.user_login import LoginError, acquire_user_token

TENANT = "11111111-1111-1111-1111-111111111111"
CLIENT = "22222222-2222-2222-2222-222222222222"
SCOPE = "api://33333333-3333-3333-3333-333333333333/Agent.Invoke"


class UserLoginTests(unittest.TestCase):
    def test_interactive_sign_in_returns_access_token_not_id_token(self):
        msal = MagicMock()
        application = msal.PublicClientApplication.return_value
        application.acquire_token_interactive.return_value = {
            "access_token": "offline-access-token", "id_token": "not-an-access-token",
        }
        with patch.dict(sys.modules, {"msal": msal}):
            self.assertEqual("offline-access-token", acquire_user_token(TENANT, CLIENT, SCOPE))
        msal.PublicClientApplication.assert_called_once_with(
            CLIENT, authority=f"https://login.microsoftonline.com/{TENANT}", enable_pii_log=False, timeout=30,
        )
        application.acquire_token_interactive.assert_called_once_with(
            scopes=[SCOPE], prompt="select_account", timeout=180,
        )

    def test_failure_reports_safe_error_code_and_correlation_not_provider_details(self):
        msal = MagicMock()
        msal.PublicClientApplication.return_value.acquire_token_interactive.return_value = {
            "error": "invalid_scope", "error_description": "private-provider-details",
            "correlation_id": TENANT, "id_token": "not-an-access-token",
        }
        with patch.dict(sys.modules, {"msal": msal}), self.assertRaises(LoginError) as failure:
            acquire_user_token(TENANT, CLIENT, SCOPE)
        self.assertIn("invalid_scope", str(failure.exception))
        self.assertIn(TENANT, str(failure.exception))
        self.assertNotIn("private-provider-details", str(failure.exception))
        self.assertNotIn("not-an-access-token", str(failure.exception))

    def test_invalid_configuration_fails_before_sign_in(self):
        for tenant, client, scope in [
            ("common", CLIENT, SCOPE), (TENANT, "", SCOPE),
            (TENANT, CLIENT, ""), (TENANT, CLIENT, "api://example/.default"),
        ]:
            with self.subTest(scope=scope), self.assertRaises(LoginError):
                acquire_user_token(tenant, client, scope)

    def test_missing_optional_dependency_has_install_instruction(self):
        with patch.dict(sys.modules, {"msal": None}), self.assertRaisesRegex(LoginError, "requirements-login.txt"):
            acquire_user_token(TENANT, CLIENT, SCOPE)


if __name__ == "__main__":
    unittest.main()
