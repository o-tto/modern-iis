#!/usr/bin/env python3
"""Compares ways to host the same .NET app: directly on Kestrel, behind nginx, Apache or IIS, and in Modern IIS.

For throwaway machines only, as administrator or root: it changes the web servers of the computer. See .github/workflows/performance.yml.
Every server keeps the settings it comes with, its request log included. The proxies get what their manuals advise for speed: connections to the app stay open.
"""
import json, os, platform, shutil, statistics, subprocess, sys, time, urllib.request
from pathlib import Path

WINDOWS = os.name == "nt"
# GitHub starts its jobs below normal priority on Windows. Services have normal priority, so they would push the load generator aside and seem slow.
EQUAL = {"creationflags": subprocess.NORMAL_PRIORITY_CLASS} if WINDOWS else {}
CONNECTIONS, SECONDS, ROUNDS = 64, 5, 5
ROOT = Path(__file__).resolve().parents[2]
APP = Path("C:/performance" if WINDOWS else "/srv/performance")


def run(*command, **more):
    print("$", *command, flush=True)
    return subprocess.run([str(c) for c in command], check=True, **more)


def start_app(port):
    environment = {**os.environ, "ASPNETCORE_URLS": f"http://127.0.0.1:{port}"}
    environment.pop("ASPNETCORE_ENVIRONMENT", None)
    subprocess.Popen(["dotnet", str(APP / "app" / "ModernIIS.App.dll")], cwd=APP / "app", env=environment, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, **EQUAL)


def nginx(port, app):
    run("apt-get", "install", "-y", "-q", "nginx")
    Path("/etc/nginx/sites-enabled/default").unlink(missing_ok=True)
    Path("/etc/nginx/conf.d/performance.conf").write_text(f"""
upstream app {{ server 127.0.0.1:{app}; keepalive {CONNECTIONS}; }}
server {{
    listen {port};
    location / {{
        proxy_pass http://app;
        proxy_http_version 1.1;
        proxy_set_header Connection "";
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }}
}}
""")
    run("systemctl", "restart", "nginx")
    return subprocess.run(["nginx", "-v"], capture_output=True, text=True).stderr.strip().split("/")[1].split()[0]


def apache(port, app):
    run("apt-get", "install", "-y", "-q", "apache2")
    Path("/etc/apache2/ports.conf").write_text(f"Listen {port}\n")
    Path("/etc/apache2/sites-available/000-default.conf").write_text(f"""
<VirtualHost *:{port}>
    ProxyPreserveHost On
    ProxyPass / http://127.0.0.1:{app}/
    ProxyPassReverse / http://127.0.0.1:{app}/
    RequestHeader set X-Forwarded-Proto http
    CustomLog ${{APACHE_LOG_DIR}}/access.log combined
</VirtualHost>
""")
    run("a2enmod", "-q", "proxy", "proxy_http", "headers")
    run("a2ensite", "-q", "000-default")
    run("systemctl", "restart", "apache2")
    return subprocess.run(["apache2", "-v"], capture_output=True, text=True).stdout.split("/")[1].split()[0]


def iis(port, model):
    folder = APP / model
    shutil.copytree(APP / "app", folder)
    (folder / "web.config").write_text(f"""<?xml version="1.0" encoding="utf-8"?>
<configuration><system.webServer>
  <handlers><add name="aspNetCore" path="*" verb="*" modules="AspNetCoreModuleV2" resourceType="Unspecified" /></handlers>
  <aspNetCore processPath="dotnet" arguments=".\\ModernIIS.App.dll" hostingModel="{model}" />
</system.webServer></configuration>""")
    appcmd = r"C:\Windows\System32\inetsrv\appcmd.exe"
    run(appcmd, "add", "apppool", f"/name:{model}", "/managedRuntimeVersion:")
    run(appcmd, "add", "site", f"/name:{model}", f"/bindings:http/*:{port}:", f"/physicalPath:{str(folder)}")
    run(appcmd, "set", "app", f"{model}/", f"/applicationPool:{model}")


def modern_iis(port):
    program = ROOT / "release" / ("win-x64/ModernIIS.exe" if WINDOWS else "linux-x64/ModernIIS")
    data = APP / "settings"
    data.mkdir()
    shutil.copytree(APP / "app", APP / "modern")
    (data / "modern-iis.json").write_text(json.dumps({
        "sites": [{"id": 1, "name": "app", "physicalPath": str(APP / "modern"), "applicationPool": "app", "bindings": [{"port": port}]}],
        "applicationPools": [{"name": "app"}]}))
    if WINDOWS:
        user = subprocess.run(["powershell", "-NoProfile", "-Command", "[Security.Principal.WindowsIdentity]::GetCurrent().User.Value"], capture_output=True, text=True, check=True).stdout.strip()
    else:
        program.chmod(0o755)
        user = os.environ.get("SUDO_UID", "0")
    run(program, "--setup", "install", user, data, "--yes")


def wait(port):
    for _ in range(120):
        try:
            with urllib.request.urlopen(f"http://127.0.0.1:{port}/", timeout=5) as answer:
                if answer.read() == b"Hello": return
        except OSError: pass
        time.sleep(0.5)
    sys.exit(f"Nothing answers on port {port}.")


def load(port, path, seconds, connections=CONNECTIONS):
    """Returns the requests per second."""
    command = ["bombardier", "-c", connections, "-d", f"{seconds}s", "-p", "r", "-o", "json", f"http://127.0.0.1:{port}{path}"]
    result = json.loads(subprocess.run([str(c) for c in command], check=True, capture_output=True, text=True, **EQUAL).stdout)["result"]
    wrong = sum(result[k] for k in ("req1xx", "req3xx", "req4xx", "req5xx", "others"))
    if wrong: print(f"{wrong} requests failed on port {port}: {result['errors']}", flush=True)
    # Apache now and then closes a connection when it replaces one of its processes.
    if wrong > result["req2xx"] / 10_000: sys.exit(f"{wrong} requests failed on port {port}: {result}")
    return result["req2xx"] / result["timeTakenSeconds"]


def main():
    if not WINDOWS and os.nice(0) != 0: sys.exit("Start this with normal priority, like the services that it measures.")
    shutil.rmtree(APP, ignore_errors=True)
    run("dotnet", "publish", ROOT / "tests/Performance/App", "-c", "Release", "-o", APP / "app", "--nologo", "-v", "q")
    servers = {"Kestrel, without a web server in front": 7100}
    start_app(7100)
    if WINDOWS:
        iis(7101, "inprocess"); servers["IIS, app inside IIS (in-process)"] = 7101
        iis(7102, "outofprocess"); servers["IIS, app next to IIS (out-of-process)"] = 7102
    else:
        start_app(7201); servers[f"nginx {nginx(7101, 7201)}"] = 7101
        start_app(7202); servers[f"Apache {apache(7102, 7202)}"] = 7102
    modern_iis(7103); servers["Modern IIS"] = 7103

    for port in servers.values(): wait(port)
    for port in servers.values():
        for path in ("/", "/page"): load(port, path, 10)
    found = {name: ([], [], []) for name in servers}
    for turn in range(ROUNDS):  # one after the other and each time in another order, so that a slow moment of the machine does not hit only one of them
        order = list(servers.items())
        for name, port in order[turn % len(order):] + order[:turn % len(order)]:
            # The clock of Windows is too coarse for one request, so its time comes from many that follow each other.
            now = load(port, "/", SECONDS), load(port, "/page", SECONDS), 1000 / load(port, "/", SECONDS, connections=1)
            for values, value in zip(found[name], now): values.append(value)
            print(name, [round(v[-1], 2) for v in found[name]], flush=True)

    lines = [f"{platform.system()} {platform.release()}, {os.cpu_count()} processors, {CONNECTIONS} connections, middle of {ROUNDS} rounds of {SECONDS} seconds", "",
             "| Hosting | Small answers per second | 50 kB pages per second | Time of one request |", "|---|---:|---:|---:|"]
    for name, values in found.items():
        small, large, alone = map(statistics.median, values)
        lines.append(f"| {name} | {small:,.0f} | {large:,.0f} | {alone:.2f} ms |")
    text = "\n".join(lines)
    print(text)
    print("::notice::" + text.replace("\n", "%0A"))
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"): Path(summary).write_text(text + "\n", encoding="utf-8")


main()
