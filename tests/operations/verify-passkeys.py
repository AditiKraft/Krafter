"""Exercise passkey management and sign-in against a running Krafter UI.

Use a disposable password account with TOTP disabled and a trusted HTTPS origin.
Set KRAFTER_TEST_UI, KRAFTER_TEST_EMAIL and KRAFTER_TEST_PASSWORD. Install Python
Playwright and Chromium (`python -m playwright install chromium`), or set
KRAFTER_TEST_CHROMIUM to an existing Chromium executable.
"""

import os
import re
from uuid import uuid4

from playwright.sync_api import expect, sync_playwright


def verify(page, origin, email, password):
    name = "Browser test " + uuid4().hex[:8]
    renamed = name + " renamed"
    settings = origin + "/account/passkeys"
    login = origin + "/login?ReturnUrl=/account/passkeys"

    def sign_in_with_password(tab):
        tab.goto(login)
        tab.locator("#webassembly-loading-spinner").wait_for(state="hidden")
        tab.get_by_label("Email", exact=True).fill(email)
        tab.get_by_label("Password", exact=True).fill(password)
        tab.locator('form button[type="submit"]').click()
        expect(tab).to_have_url(settings)

    def sign_in_again():
        page.get_by_role("button", name="Sign in again", exact=True).click()
        page.get_by_role("button", name=re.compile(r"Sign in with a passkey$")).wait_for()

    sign_in_with_password(page)
    page.get_by_label("Passkey name", exact=True).fill(name)
    add = page.get_by_role("button", name="Add passkey", exact=True)
    expect(add).to_be_disabled()
    page.get_by_label("Current password", exact=True).fill(password)
    add.click()
    sign_in_again()

    # Signing in through a new document also exercises cookie synchronization.
    page.goto(login)
    page.locator("#webassembly-loading-spinner").wait_for(state="hidden")
    page.get_by_role("button", name=re.compile(r"Sign in with a passkey$")).click()
    expect(page).to_have_url(settings)
    page.reload()
    expect(page.get_by_text(name, exact=True)).to_be_visible()

    page.get_by_role("listitem").filter(has_text=name).get_by_role("button", name="Rename", exact=True).click()
    page.get_by_label("New passkey name", exact=True).fill(renamed)
    page.get_by_role("button", name="Save name", exact=True).click()
    expect(page.get_by_text(renamed, exact=True)).to_be_visible()

    delete = page.get_by_role("listitem").filter(has_text=renamed).get_by_role("button", name="Delete", exact=True)
    expect(delete).to_be_disabled()
    page.get_by_label("Current password", exact=True).fill(password)
    delete.click()
    page.get_by_role("dialog").get_by_role("button", name="Delete", exact=True).click()
    stale_sign_in = page.get_by_role("button", name="Sign in again", exact=True)
    expect(stale_sign_in).to_be_visible()

    # A stale settings tab must preserve the new session established in another tab.
    current = page.context.new_page()
    sign_in_with_password(current)
    current.get_by_label("Passkey name", exact=True).wait_for()
    old_document = page.evaluate("performance.timeOrigin")
    stale_sign_in.click()
    page.wait_for_function("previous => performance.timeOrigin !== previous", arg=old_document)
    current.reload()
    current.get_by_label("Passkey name", exact=True).wait_for()
    expect(current.get_by_text(renamed, exact=True)).to_have_count(0)
    assert current.evaluate("""async () => {
        const response = await fetch('/api/tokens/current');
        return response.ok && !response.redirected && !!(await response.json()).data?.token;
    }""")


if __name__ == "__main__":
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
        verify(page, os.environ["KRAFTER_TEST_UI"].rstrip("/"), os.environ["KRAFTER_TEST_EMAIL"],
               os.environ["KRAFTER_TEST_PASSWORD"])
        browser.close()
        print("Passed Chromium passkey enrollment, sign-in, rename, deletion and cross-tab session checks.")
