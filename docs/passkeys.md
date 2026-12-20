# Passkeys

A passkey lets you sign in with your device PIN, biometrics, or a security key. Krafter supports passkeys in both hosting modes. Each passkey belongs to one account at its tenant’s public UI address.

## Add and use a passkey

1. Sign in and open **Account → Passkeys**. Enter a name such as “My phone”.
2. Verify your identity. If you have two-factor authentication enabled, use an authenticator or recovery code. Otherwise, use your password. For a Google-only account, sign in with Google and confirm the code sent to your verified email within five minutes.
3. Select **Add passkey** and follow your device’s prompt. Adding a passkey revokes existing sessions. Select **Sign in again**.
4. At the login page, select **Sign in with a passkey**. Choose the account on your device and confirm. If your account has two-factor authentication enabled, complete that step too.

You can keep up to ten passkeys. Open the same account page to rename a key or delete a lost key. Deleting a key requires identity verification and revokes existing sessions. You can still sign in with your existing password or linked Google account. A device or password manager may keep its local entry after you delete a key from Krafter.

If you use a recovery code, starting registration spends it even if you cancel the device prompt. Krafter keeps your last recovery code available for sign-in. If another device spends that last code while the prompt is open, registration stops and the other device stays signed in. To add or delete a passkey with only one code left, use your authenticator or generate new codes under **Account → Two-factor authentication** first.

## Deployment

- Apply the `AddPasskeys` migration to each application database before deploying the application. It adds the `AspNetUserPasskeys` table. The tenant registry reuses the existing Google login transaction table for short-lived challenges.
- Keep the tenant registry and application tables in the same PostgreSQL database. Registration saves the proof and challenge together on one connection. After upgrading, restart any prompt opened on the previous version.
- Serve the UI over HTTPS. Configure `Urls:RootUiUrl` and, where applicable, `Urls:TenantBaseDomain` to match the public addresses users open. Krafter uses each tenant’s UI hostname as its WebAuthn relying party ID and checks the full UI origin, including the port. Changing the hostname requires users to enroll new passkeys at the new address. [URL configuration](url-configuration.md)
- Keep the authentication Data Protection keys shared and persistent across backend instances. Krafter uses them to protect the short-lived state between the two steps of registration or sign-in. [Key storage and deployment](two-factor-authentication.md)
- Use a browser that supports WebAuthn JSON serialization, a passkey provider that supports discoverable credentials, and a device with user verification enabled. The private key stays with the user’s authenticator or passkey provider. [ASP.NET Core passkey support](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/passkeys?view=aspnetcore-10.0)

## Authentication flow

The browser calls the passkey endpoints under `/api/passkeys` on the UI host. Registration and sign-in each start with a one-use challenge that expires after five minutes. Each tab selects a separate short-lived, host-only, HttpOnly cookie so simultaneous prompts can finish independently. In split-host deployments, the UI host forwards that binding to the backend. Registration also binds the challenge to the signed-in account, login email, session, and tenant. If the login email changes during setup, start again.

The backend uses ASP.NET Core Identity’s `IPasskeyHandler<ApplicationUser>` to verify the browser response. A verified assertion continues through Krafter’s primary login flow. Clients receive the same `Response<LoginResponse>` contract as password sign-in and must complete any pending 2FA challenge before receiving tokens.
