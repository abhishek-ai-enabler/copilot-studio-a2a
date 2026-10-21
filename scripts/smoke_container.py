"""Verify a built image without network access, real credentials or agent calls."""

import argparse
import json
import subprocess
import time
import uuid


def docker(*args, check=True):
    return subprocess.run(
        ["docker", *args], check=check, text=True,
        stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=90,
    )


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--image", required=True)
    args = parser.parse_args()
    name = "a2a-smoke-" + uuid.uuid4().hex
    volume = name + "-state"
    created_volume = False
    created_container = False

    def execute(*command):
        return docker("exec", name, *command).stdout.strip()

    def get(path):
        return json.loads(execute(
            "curl", "--fail", "--silent", "--show-error", "--max-time", "5",
            "http://localhost:8080" + path,
        ))

    def wait_ready():
        for _ in range(45):
            state = json.loads(docker("inspect", name).stdout)[0]["State"]
            require(state["Running"], "Container exited before becoming ready.")
            if state.get("Health", {}).get("Status") == "healthy":
                return
            time.sleep(1)
        raise RuntimeError("Container did not become healthy within 45 seconds.")

    try:
        image = json.loads(docker("image", "inspect", args.image).stdout)[0]
        require(
            image["Os"] == "linux" and image["Architecture"] == "amd64",
            "Expected a linux/amd64 image; build with --platform linux/amd64.",
        )
        require(image["Config"]["User"] == "1654", "Expected the .NET non-root UID 1654.")
        docker("volume", "create", volume)
        created_volume = True
        docker(
            "create", "--name", name, "--network", "none", "--read-only",
            "--tmpfs", "/tmp:rw,noexec,nosuid,size=64m",
            "--mount", "type=volume,src=" + volume + ",dst=/var/lib/copilot-studio-a2a",
            "-e", "CopilotStudio__EnvironmentId=11111111-1111-1111-1111-111111111111",
            "-e", "CopilotStudio__SchemaName=smoke_agent",
            "-e", "CopilotStudio__ConnectionUrl=",
            "-e", "CopilotStudio__AzureAd__TenantId=22222222-2222-2222-2222-222222222222",
            "-e", "CopilotStudio__AzureAd__ClientId=33333333-3333-3333-3333-333333333333",
            "-e", "CopilotStudio__AzureAd__Audience=api://33333333-3333-3333-3333-333333333333",
            "-e", "CopilotStudio__AzureAd__ClientSecret=offline-smoke-not-a-real-credential",
            "-e", "A2A__AgentUrl=https://agent.example/a2a/copilot-studio",
            args.image,
        )
        created_container = True
        docker("start", name)
        wait_ready()
        require(get("/health/live") == {"status": "live"}, "Incorrect liveness response.")
        ready = get("/health/ready")
        require(
            ready == {
                "status": "ready", "harness": "standard", "protocol": "1.0",
                "state": "single-instance-sqlite",
            },
            "Incorrect readiness response.",
        )
        card = get("/.well-known/agent-card.json")
        require(card == get("/a2a/copilot-studio/.well-known/agent-card.json"), "Card aliases differ.")
        require(any(
            interface.get("url") == "https://agent.example/a2a/copilot-studio"
            and interface.get("protocolBinding") == "JSONRPC"
            and interface.get("protocolVersion") == "1.0"
            for interface in card.get("supportedInterfaces", [])
        ), "Card does not advertise the configured A2A 1.0 interface.")
        require(
            card.get("skills") and card.get("securitySchemes") and card.get("securityRequirements"),
            "Card is missing skills or authentication metadata.",
        )
        status = execute(
            "curl", "--silent", "--show-error", "--max-time", "5",
            "--output", "/dev/null", "--write-out", "%{http_code}",
            "-X", "POST", "http://localhost:8080/a2a/copilot-studio",
        )
        require(status == "401", "Unauthenticated invocation was not rejected with HTTP 401.")
        require(
            execute("stat", "-c", "%a:%u", "/var/lib/copilot-studio-a2a/state") == "700:1654",
            "State directory is not private and owned by the non-root user.",
        )
        require(execute("dotnet", "--list-sdks") == "", "Runtime image unexpectedly contains an SDK.")
        execute("sh", "-c", "test ! -e /app/Program.cs && test ! -e /app/Services && test ! -e /app/appsettings.Development.json")
        execute("sh", "-c", "test -s /var/lib/copilot-studio-a2a/state/conversations.db && printf persistent > /var/lib/copilot-studio-a2a/state/smoke-marker")
        # Replace the container, not just its process, to prove volume persistence.
        docker("stop", "--time", "10", name)
        clone = docker("inspect", name).stdout
        environment = json.loads(clone)[0]["Config"]["Env"]
        docker("rm", name)
        created_container = False
        command = [
            "create", "--name", name, "--network", "none", "--read-only",
            "--tmpfs", "/tmp:rw,noexec,nosuid,size=64m",
            "--mount", "type=volume,src=" + volume + ",dst=/var/lib/copilot-studio-a2a",
        ]
        for variable in environment:
            command.extend(["-e", variable])
        docker(*command, args.image)
        created_container = True
        docker("start", name)
        wait_ready()
        require(get("/health/ready") == ready, "State store failed after container replacement.")
        require(
            execute("cat", "/var/lib/copilot-studio-a2a/state/smoke-marker") == "persistent",
            "Mounted state was lost after container replacement.",
        )
        print("PASS: non-root Linux image; health; A2A card; HTTP 401; private SQLite; persistent volume; no SDK/source.")
        print("No external network, real credential or agent invocation was used.")
    except (subprocess.SubprocessError, RuntimeError, KeyError, ValueError) as error:
        if created_container:
            print(docker("logs", "--tail", "60", name, check=False).stdout)
        raise SystemExit(f"FAIL: {error}") from error
    finally:
        if created_container:
            result = docker("rm", "--force", name, check=False)
            require(result.returncode == 0, "Could not remove smoke-test container: " + result.stdout)
        if created_volume:
            result = docker("volume", "rm", volume, check=False)
            require(result.returncode == 0, "Could not remove smoke-test volume: " + result.stdout)


if __name__ == "__main__":
    main()
