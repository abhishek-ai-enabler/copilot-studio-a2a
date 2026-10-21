"""Optional interactive user sign-in. Tokens stay in MSAL's in-memory cache."""

from __future__ import annotations

import re
from uuid import UUID


class LoginError(RuntimeError):
    pass


def acquire_user_token(tenant_id: str, client_id: str, scope: str) -> str:
    try:
        tenant_id = str(UUID(tenant_id))
        client_id = str(UUID(client_id))
    except ValueError:
        raise LoginError("--login requires --tenant-id and --client-id GUIDs.") from None
    if not scope or any(char.isspace() for char in scope) or scope.endswith("/.default"):
        raise LoginError("--scope must be the adapter's explicit delegated scope, not .default.")

    try:
        from msal import PublicClientApplication
    except ImportError:
        raise LoginError("Install browser sign-in support: pip install -r samples/requirements-login.txt") from None

    application = PublicClientApplication(
        client_id, authority=f"https://login.microsoftonline.com/{tenant_id}",
        enable_pii_log=False, timeout=30,
    )
    result = application.acquire_token_interactive(
        scopes=[scope], prompt="select_account", timeout=180,
    )
    token = result.get("access_token")
    if isinstance(token, str) and token:
        return token

    code = result.get("error", "")
    code = code if isinstance(code, str) and re.fullmatch(r"[a-zA-Z0-9_]{1,80}", code) else "unknown_error"
    correlation = result.get("correlation_id", "")
    try:
        correlation = str(UUID(str(correlation)))
    except ValueError:
        correlation = "unavailable"
    raise LoginError(
        f"User sign-in failed ({code}; correlation {correlation}). "
        "Check the localhost public-client redirect, delegated scope, consent and Conditional Access. "
        "No agent invocation was sent."
    )
