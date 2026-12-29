"""Exercise passkey management and sign-in against a running Krafter UI.

Use a disposable password account with TOTP disabled and a trusted HTTPS origin.
Set KRAFTER_TEST_UI, KRAFTER_TEST_EMAIL and KRAFTER_TEST_PASSWORD. Install Python
Playwright and Chromium (`python -m playwright install chromium`), or set
KRAFTER_TEST_CHROMIUM to an existing Chromium executable.

Run `python tests/operations/verify-passkeys.py --mfa` on a fresh disposable
database for each generated host. This mode enrolls TOTP, consumes recovery
codes and leaves MFA enabled. Discard the database afterwards. If using the
same host, run the default password-only flow first and allow a minute for
the authentication rate limit to reset. Keep browser tracing off.
"""

import argparse
import base64
import hmac
import json
import os
import re
import time
import traceback
from urllib.parse import unquote
from uuid import uuid4

from playwright.sync_api import expect, sync_playwright


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def totp(key, step):
    digest = hmac.digest(key, step.to_bytes(8, "big"), "sha1")
    offset = digest[-1] & 15
    number = int.from_bytes(digest[offset:offset + 4], "big") & 0x7fffffff
    return f"{number % 1_000_000:06d}"


def select_checkbox(page, label):
    # Radzen hides the native checkbox and renders a clickable box beside the label.
    page.get_by_text(label, exact=True).locator("..").locator(".rz-chkbox-box").click()


def enroll_authenticator(page, password):
    page.get_by_label("Current password", exact=True).fill(password)
    page.get_by_role("button", name="Set up authenticator", exact=True).click()
    key = base64.b32decode(page.locator("p > code").inner_text().strip())
    step = int(time.time()) // 30
    page.get_by_label("Six-digit authenticator code", exact=True).fill(totp(key, step))
    page.get_by_role("button", name="Verify and enable", exact=True).click()
    codes = page.locator("li > code")
    expect(codes).to_have_count(10)
    recovery = codes.all_inner_texts()
    select_checkbox(page, "I have saved these recovery codes in a safe place.")
    page.get_by_role("button", name="I saved my codes — sign in again", exact=True).click()
    page.get_by_label("Email", exact=True).wait_for()
    return key, step, recovery


def credential_state(page):
    # A revoked session can remain in this tab until sign-in completes.
    cookies = {item["name"]: item["value"] for item in page.context.cookies(page.url)
               if item["name"].split(".")[0] in ("krafterSession", "authToken", "refreshToken")}
    return cookies, page.evaluate("() => [localStorage.authToken, localStorage.refreshToken]")


def check_session(page, method, mfa):
    cookies, stored = credential_state(page)
    sid = cookies.get("krafterSession", "")
    require(re.fullmatch("[a-f0-9]{32}", sid) and cookies.get("authToken." + sid)
            and cookies.get("refreshToken." + sid), "Missing session-specific credentials.")
    token, refresh = [json.loads(value) for value in stored]
    claims = json.loads(base64.urlsafe_b64decode(token.split(".")[1] + "=="))
    require(claims["sid"] == sid and claims["amr"] == method and claims["mfa"] == str(mfa).lower(),
            "Unexpected authentication claims.")
    require(token == cookies["authToken." + sid] and refresh.startswith(sid + ".")
            and refresh == unquote(cookies["refreshToken." + sid]),
            "Browser credentials belong to different sessions.")
    require(page.evaluate("""async () => {
        const response = await fetch('/api/tokens/current');
        if (!response.ok || response.redirected) return false;
        const {data} = await response.json();
        return data?.token === JSON.parse(localStorage.authToken) &&
               data?.refreshToken === JSON.parse(localStorage.refreshToken);
    }"""), "The server did not confirm the browser session.")
    return sid


def verify_google_completion(page, origin, email, password):
    # Keep the real browser nonce, session refresh and redirect. Stand in for Google
    # with a successful login from the disposable account on this same test host.
    def complete_login(route):
        route.continue_(url=origin + "/api/tokens", post_data=json.dumps({"email": email, "password": password}))

    page.route(origin + "/authentication/google/start**", lambda route: route.fulfill(
        status=302, headers={"Location": "/google-complete#handoff=test&returnUrl=%2Faccount%2Fpasskeys"}))
    page.route(origin + "/api/external-auth/google", complete_login, times=1)
    page.goto(origin + "/login?ReturnUrl=/account/passkeys")
    page.locator("#webassembly-loading-spinner").wait_for(state="hidden")
    page.get_by_role("button", name="Sign in with Google", exact=True).click()
    expect(page).to_have_url(origin + "/account/passkeys")
    expect(page.get_by_role("heading", name="Your passkeys", exact=True)).to_be_visible()


def assert_passkey_login(page, url, mfa):
    # Chromium can discard a response before Playwright reads its body. For MFA,
    # inspect this one response at receipt and pass it to the browser unchanged.
    captured = {}
    session = page.context.new_cdp_session(page) if mfa else None

    def read_response(event):
        request = {"requestId": event["requestId"]}
        try:
            if event.get("responseStatusCode") == 200:
                captured.update(session.send("Fetch.getResponseBody", request))
        finally:
            session.send("Fetch.continueRequest", request)

    try:
        if session:
            session.once("Fetch.requestPaused", read_response)
            session.send("Fetch.enable", {"patterns": [{"urlPattern": url, "requestStage": "Response"}]})
        with page.expect_response(url) as primary:
            page.get_by_role("button", name=re.compile(r"Sign in with a passkey$")).click()
        require(primary.value.ok, "Passkey assertion failed.")
    finally:
        if session:
            session.detach()

    if mfa:
        require(captured.get("body"), "Missing passkey challenge response.")
        body = captured["body"]
        pending = json.loads(base64.b64decode(body) if captured["base64Encoded"] else body)["data"]
        require(pending.get("requiresTwoFactor") and (pending.get("challenge") or {}).get("id")
                and pending.get("tokens") is None, "Passkey login must return only an MFA challenge.")


def verify(page, origin, email, password, mfa=False):
    name = "Browser test " + uuid4().hex[:8]
    renamed = name + " renamed"
    settings = origin + "/account/passkeys"
    login = origin + "/login?ReturnUrl=/account/passkeys"

    recovery = []

    def enter_recovery_code(tab, label):
        select_checkbox(tab, "Use a recovery code")
        tab.get_by_label(label, exact=True).fill(recovery.pop())

    def sign_in_with_password(tab, target="/account/passkeys"):
        tab.goto(origin + "/login?ReturnUrl=" + target)
        tab.locator("#webassembly-loading-spinner").wait_for(state="hidden")
        tab.get_by_label("Email", exact=True).fill(email)
        tab.get_by_label("Password", exact=True).fill(password)
        tab.locator('form button[type="submit"]').click()
        if recovery:
            enter_recovery_code(tab, "Verification or recovery code")
            tab.get_by_role("button", name="Verify", exact=True).click()
        expect(tab).to_have_url(origin + target)

    def verify_passkey_change():
        if mfa:
            enter_recovery_code(page, "Authenticator or recovery code")
        else:
            page.get_by_label("Current password", exact=True).fill(password)

    def sign_in_again():
        page.get_by_role("button", name="Sign in again", exact=True).click()
        page.get_by_role("button", name=re.compile(r"Sign in with a passkey$")).wait_for()

    if mfa:
        sign_in_with_password(page, "/account/two-factor")
        key, enrollment_step, recovery = enroll_authenticator(page, password)

    sign_in_with_password(page)
    page.get_by_label("Passkey name", exact=True).fill(name)
    add = page.get_by_role("button", name="Add passkey", exact=True)
    expect(add).to_be_disabled()
    verify_passkey_change()
    add.click()
    sign_in_again()

    # Signing in through a new document also exercises cookie synchronization.
    page.goto(login)
    page.locator("#webassembly-loading-spinner").wait_for(state="hidden")
    before = credential_state(page)
    assert_passkey_login(page, origin + "/api/passkeys/login", mfa)
    if mfa:
        verification = page.get_by_label("Verification or recovery code", exact=True)
        expect(verification).to_be_visible()
        expect(page).to_have_url(login)
        require(before == credential_state(page), "Pending MFA changed browser credentials.")
        require(page.evaluate("async () => (await fetch('/api/tokens/current')).status") == 401,
                "A session was accepted before MFA completion.")
        # Confirmation consumed its 30-second step. Use a fresh code for sign-in.
        time.sleep(max(0, (enrollment_step + 1) * 30 - time.time()))
        verification.fill(totp(key, int(time.time()) // 30))
        with page.expect_response(origin + "/api/two-factor/login") as completed:
            page.get_by_role("button", name="Verify", exact=True).click()
        # Navigation can discard the response body. Verify the issued credentials
        # against the server after reload in check_session below.
        require(completed.value.ok, f"MFA completion returned HTTP {completed.value.status}.")
    expect(page).to_have_url(settings)
    page.reload()
    expect(page.get_by_text(name, exact=True)).to_be_visible()
    check_session(page, "passkey", mfa)

    page.get_by_role("listitem").filter(has_text=name).get_by_role("button", name="Rename", exact=True).click()
    page.get_by_label("New passkey name", exact=True).fill(renamed)
    page.get_by_role("button", name="Save name", exact=True).click()
    expect(page.get_by_text(renamed, exact=True)).to_be_visible()

    delete = page.get_by_role("listitem").filter(has_text=renamed).get_by_role("button", name="Delete", exact=True)
    expect(delete).to_be_disabled()
    verify_passkey_change()
    delete.click()
    page.get_by_role("dialog").get_by_role("button", name="Delete", exact=True).click()
    stale_sign_in = page.get_by_role("button", name="Sign in again", exact=True)
    expect(stale_sign_in).to_be_visible()

    # A stale settings tab must preserve the new session established in another tab.
    current = page.context.new_page()
    sign_in_with_password(current)
    current.get_by_label("Passkey name", exact=True).wait_for()
    current_sid = check_session(current, "pwd", mfa)
    old_document = page.evaluate("performance.timeOrigin")
    stale_sign_in.click()
    page.wait_for_function("previous => performance.timeOrigin !== previous", arg=old_document)
    current.reload()
    current.get_by_label("Passkey name", exact=True).wait_for()
    expect(current.get_by_text(renamed, exact=True)).to_have_count(0)
    require(check_session(current, "pwd", mfa) == current_sid, "A stale tab replaced the new session.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--mfa", action="store_true", help="Enroll and verify TOTP on a disposable database.")
    args = parser.parse_args()
    # Playwright debug output and failure call logs can contain the inputs to fill().
    os.environ.pop("DEBUG", None)
    with sync_playwright() as playwright:
        browser = playwright.chromium.launch(executable_path=os.environ.get("KRAFTER_TEST_CHROMIUM"))
        context = browser.new_context()
        page = context.new_page()
        page.set_default_timeout(30_000)
        expect.set_options(timeout=30_000)
        session = context.new_cdp_session(page)
        session.send("WebAuthn.enable")
        session.send("WebAuthn.addVirtualAuthenticator", {"options": {
            "protocol": "ctap2", "transport": "internal", "hasResidentKey": True,
            "hasUserVerification": True, "isUserVerified": True,
            "automaticPresenceSimulation": True,
        }})
        try:
            origin = os.environ["KRAFTER_TEST_UI"].rstrip("/")
            email = os.environ["KRAFTER_TEST_EMAIL"]
            password = os.environ["KRAFTER_TEST_PASSWORD"]
            if not args.mfa:
                google = browser.new_page()
                verify_google_completion(google, origin, email, password)
                google.close()
            verify(page, origin, email, password, args.mfa)
        except Exception as error:
            line = next((frame.lineno for frame in reversed(traceback.extract_tb(error.__traceback__))
                         if frame.filename == __file__), 0)
            raise SystemExit(f"Chromium verification failed at line {line} ({type(error).__name__}).") from None
        finally:
            browser.close()
        mode = "with MFA" if args.mfa else "without MFA"
        print(f"Passed Chromium passkey enrollment, sign-in {mode}, rename, deletion and cross-tab session checks.")
