#!/usr/bin/env python3
"""Run the Chromium passkey checks against a validated template package on Linux.

Pass the .nupkg path and set PGPASSWORD for the disposable CI PostgreSQL service.
PGPORT overrides the default port 5432 on 127.0.0.1.
Requires .NET 10, OpenSSL 3, certutil, psql, Python Playwright and Chromium.
The four fresh databases are discarded with the service.
"""

import argparse
from contextlib import ExitStack
import os
from pathlib import Path
import secrets
import signal
import site
import ssl
import subprocess
import sys
import tempfile
import time
from urllib.request import urlopen


UI = "https://localhost:7291"
API = "https://localhost:5199"


def configure_https(home):
    # Give Kestrel, .NET clients and Chromium the same temporary trust root.
    (home / "req.cnf").write_text("[req]\ndistinguished_name = dn\n[dn]\n")
    request = ["openssl", "req", "-config", "req.cnf", "-x509", "-newkey", "rsa:2048",
               "-noenc", "-days", "1"]
    subprocess.run([*request, "-subj", "/CN=Krafter CI", "-keyout", "ca.key", "-out", "ca.pem",
                    "-addext", "basicConstraints=critical,CA:TRUE", "-addext", "subjectKeyIdentifier=hash",
                    "-addext", "keyUsage=critical,keyCertSign,cRLSign"],
                   cwd=home, check=True, stderr=subprocess.DEVNULL)
    subprocess.run([*request, "-subj", "/CN=localhost", "-CA", "ca.pem", "-CAkey", "ca.key",
                    "-keyout", "localhost.key", "-out", "localhost.pem",
                    "-addext", "subjectAltName=DNS:localhost", "-addext", "extendedKeyUsage=serverAuth",
                    "-addext", "basicConstraints=critical,CA:FALSE", "-addext", "authorityKeyIdentifier=keyid"],
                   cwd=home, check=True, stderr=subprocess.DEVNULL)
    nss = home / ".pki/nssdb"
    nss.mkdir(parents=True)
    subprocess.run(["certutil", "-d", f"sql:{nss}", "-N", "--empty-password"], check=True)
    subprocess.run(["certutil", "-d", f"sql:{nss}", "-A", "-n", "Krafter CI", "-t", "C,,",
                    "-i", home / "ca.pem"], check=True)
    # Chromium 146 moved the shared NSS database. Both paths stay inside the temporary home.
    current = home / ".local/share/pki/nssdb"
    current.parent.mkdir(parents=True)
    current.symlink_to(nss, target_is_directory=True)


def credential():
    value = "Aa1!" + secrets.token_hex(24)
    if os.environ.get("GITHUB_ACTIONS") == "true":
        print(f"::add-mask::{value}", flush=True)
    return value


def application(project):
    return ["dotnet", project / "bin/Release/net10.0" / f"{project.name}.dll"]


def stop(process):
    if process.poll() is None:
        process.terminate()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()


def start_host(hosts, project, origin, env):
    # Run the DLL directly so cleanup addresses only the process we started.
    process = subprocess.Popen(application(project), cwd=project, env=dict(env, ASPNETCORE_URLS=origin),
                               stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT)
    hosts.callback(stop, process)
    context = ssl.create_default_context(cafile=env["SSL_CERT_FILE"])
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise SystemExit(f"{project.name} exited during startup ({process.returncode}).")
        try:
            with urlopen(origin + "/health", context=context, timeout=2) as response:
                if response.status == 200:
                    return
        except OSError:
            time.sleep(0.25)
    raise SystemExit(f"{project.name} failed its HTTPS health check.")


def verify(home, src, name, split, mfa, pg_password):
    print(f"Checking {name} {'with' if mfa else 'without'} MFA", flush=True)
    port = int(os.getenv("PGPORT", "5432"))
    database = "passkeys_" + secrets.token_hex(12)
    subprocess.run(["psql", "-Xqw", "-v", "ON_ERROR_STOP=1", "-h", "127.0.0.1", "-p", str(port),
                    "-U", "krafter_test", "-d", "krafter_mfa_tests", "-c", f"CREATE DATABASE {database}"],
                   env=dict(os.environ, PGPASSWORD=pg_password), check=True)
    password = credential()
    connection = f"Host=127.0.0.1;Port={port};Database={database};Username=krafter_test"
    server = dict(os.environ, HOME=str(home), DOTNET_ENVIRONMENT="Development",
                  ASPNETCORE_ENVIRONMENT="Development", SSL_CERT_FILE=str(home / "ca.pem"),
                  Kestrel__Certificates__Default__Path=str(home / "localhost.pem"),
                  Kestrel__Certificates__Default__KeyPath=str(home / "localhost.key"),
                  ConnectionStrings__appDb=connection, PGPASSWORD=pg_password,
                  Bootstrap__RootPassword=password, SecuritySettings__JwtSettings__Key=credential(),
                  TickerQBasicAuth__Password=credential())
    migrator = src / f"{name}.Backend.Migrator"
    subprocess.run(application(migrator), cwd=migrator, env=server, check=True,
                   stdout=subprocess.DEVNULL, stderr=subprocess.STDOUT)
    with ExitStack() as hosts:
        if split:
            start_host(hosts, src / f"{name}.Backend", API, server)
        start_host(hosts, src / "UI" / f"{name}.UI.Web", UI, server)
        # Keep installed Python packages and the browser available under the isolated HOME.
        browser = dict(os.environ, HOME=str(home), PYTHONUSERBASE=site.getuserbase(),
                       XDG_DATA_HOME=str(home / ".local/share"),
                       XDG_CACHE_HOME=os.getenv("XDG_CACHE_HOME", str(Path.home() / ".cache")),
                       KRAFTER_TEST_UI=UI, KRAFTER_TEST_EMAIL="admin@example.com",
                       KRAFTER_TEST_PASSWORD=password)
        script = Path(__file__).with_name("verify-passkeys.py")
        subprocess.run([sys.executable, script] + (["--mfa"] if mfa else []), env=browser, check=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", type=Path)
    args = parser.parse_args()
    pg_password = os.environ.pop("PGPASSWORD", None)
    if not pg_password:
        parser.error("PGPASSWORD is required for the disposable PostgreSQL service.")
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(1))
    with tempfile.TemporaryDirectory(prefix="krafter-passkeys-") as directory:
        root = Path(directory)
        hive = ["--debug:custom-hive", root / "hive"]
        subprocess.run(["dotnet", "new", "install", args.package.resolve(strict=True), *hive],
                       cwd=root, check=True)
        home = root / "home"
        home.mkdir()
        configure_https(home)
        for template, name in (("krafter", "PasskeySplit"), ("krafter-single", "PasskeySingle")):
            output = root / name
            subprocess.run(["dotnet", "new", template, "--name", name, "--output", output,
                            "--no-update-check", *hive], cwd=root, check=True)
            subprocess.run(["dotnet", "build", f"{name}.slnx", "-c", "Release", "-v", "quiet"],
                           cwd=output, check=True)
            for mfa in (False, True):
                verify(home, output / "src", name, template == "krafter", mfa, pg_password)


if __name__ == "__main__":
    main()
