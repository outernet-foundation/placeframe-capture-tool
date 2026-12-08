import hashlib
import sys
from dataclasses import dataclass
from pathlib import Path


@dataclass(frozen=True)
class ZedService:
    # Image base name and derived bake target — the same string by
    # construction.
    name: str
    # Env var compose.rig.yml uses to override the image (`${X:-default}`). Asymmetric
    # with name (`zed-capture` → `ZED_IMAGE`, not `ZED_CAPTURE_IMAGE`), so listed explicitly.
    image_env: str
    # Env var name carrying the service's tree tag.
    sha_key: str


@dataclass(frozen=True)
class StockImage:
    # Key into boatyard.lock.yml carrying the arm64 manifest reference.
    image_env: str


@dataclass(frozen=True)
class SdkModel:
    # URL the SDK downloads the model from on first use.
    url: str
    # Name the SDK stores it under in ZED_RESOURCES_DIR (the URL's last
    # segment is not always the stored name — the tracking model's URL says
    # positional_tracking_2_2, the file is positional_tracking_2.2.model).
    filename: str
    # Size and sha256 pin the model to the SDK version: the ZED_BASE_IMAGE
    # digest in boatyard.lock.yml locks the SDK, and the SDK expects exactly
    # these bytes for it.
    size: int
    sha256: str


# Every first-party image the box runs is cross-built (arm64) by
# `install-zed --build` and pushed to the host's local registry, or pulled
# from ghcr.io otherwise.
ZED_SERVICES: tuple[ZedService, ...] = (
    ZedService("zed-capture", "ZED_IMAGE", "ZED_CAPTURE_SHA"),
    ZedService("aoa-bridge", "AOA_BRIDGE_IMAGE", "AOA_BRIDGE_SHA"),
    ZedService("aoa-gateway", "AOA_GATEWAY_IMAGE", "AOA_GATEWAY_SHA"),
)

# Observability stock images consumed straight from the org mirror,
# full per-arch arm64 refs from boatyard.lock.yml — never built locally,
# pulled on the host and shipped to the box in both install modes.
ZED_STOCK_IMAGES: tuple[StockImage, ...] = (
    StockImage("LOKI_IMAGE"),
    StockImage("ALLOY_IMAGE"),
)

# Transport tag pinned onto digest-pulled stock images before `docker save`.
STOCK_IMAGE_SHIP_TAG = "placeframe-ship"

REPO_ROOT = Path(__file__).resolve().parents[4]
COMPOSE_SOURCE = REPO_ROOT / "compose.rig.yml"
SYSTEMD_UNIT_SOURCE = REPO_ROOT / "workloads" / "zed-capture" / "placeframe-zed.service"
WAIT_FOR_ZED_CAMERA_SOURCE = REPO_ROOT / "workloads" / "zed-capture" / "wait_for_zed_camera.py"
LOKI_BOX_CONFIG_SOURCE = REPO_ROOT / "workloads" / "zed-capture" / "box.yaml"
ALLOY_CONFIG_SOURCE = REPO_ROOT / "workloads" / "zed-capture" / "config.alloy"
LOCK_FILE = REPO_ROOT / "boatyard.lock.yml"
# uv run sets VIRTUAL_ENV but does not add .venv/bin to PATH, so the
# boatyard console script is not findable in a subprocess.
BOATYARD_BIN = str(Path(sys.executable).parent / "boatyard")
REMOTE_DIR = "~/.placeframe"
REMOTE_COMPOSE = f"{REMOTE_DIR}/compose.rig.yml"
REMOTE_WAIT_FOR_ZED_CAMERA = f"{REMOTE_DIR}/wait_for_zed_camera.py"
REMOTE_LOKI_CONFIG = f"{REMOTE_DIR}/box.yaml"
REMOTE_ALLOY_CONFIG = f"{REMOTE_DIR}/config.alloy"
# Shared exec line for the offline camera-open assertion and the pre-seed serial probe.
CAMERA_OPEN_PROBE = (
    f"sudo docker compose -f {REMOTE_COMPOSE} exec zed-capture uv run --no-sync python -m src.open_camera_probe"
)
# Box-side source of the compose bind mount into the container's
# /usr/local/zed/settings — where the seeded per-camera calibration lives.
ZED_SETTINGS_DIR = "/usr/local/zed/settings"
# Stereolabs' factory-calibration service; the calibration conf is one of
# the artifacts install-zed fetches from stereolabs.com on the host at seed
# time (the SDK models below are the others).
CALIBRATION_DOWNLOAD_URL = "https://calib.stereolabs.com/?SN={serial}"
# Box-side source of the compose bind mount into the container's
# /usr/local/zed/resources — where the seeded SDK model files live.
ZED_RESOURCES_DIR = "/usr/local/zed/resources"
# A ZED_BASE_IMAGE relock to a different SDK version must re-derive every entry.
SDK_MODELS: tuple[SdkModel, ...] = (
    SdkModel(
        url="http://download.stereolabs.com/ai/model/neural_depth_light_5.2.model",
        filename="neural_depth_light_5.2.model",
        size=8_636_419,
        sha256="d1194189d0db31632406e7d34474852335c7102ba4ff46854597dfc9c923163f",
    ),
    SdkModel(
        url="http://download.stereolabs.com/tracking_model/positional_tracking_2_2",
        filename="positional_tracking_2.2.model",
        size=33_279_104,
        sha256="21ff75426ea1d66bc52b6cd978eef4c30153d9afc0c1f8fa6fcd001448f80554",
    ),
)
# All installer ssh state is repo-scoped under the gitignored .placeframe/.
SSH_STATE_DIR = REPO_ROOT / ".placeframe" / "ssh"
SSH_KEY = SSH_STATE_DIR / "id_ed25519"
SSH_KNOWN_HOSTS = SSH_STATE_DIR / "known_hosts"
# Keyed on the checkout so concurrent installs from two clones never ride
# one master (each clone deploys its own key); %C hashes the ssh target.
SSH_SOCKET = f"/tmp/install-zed-ssh-{hashlib.sha256(str(REPO_ROOT).encode()).hexdigest()[:8]}-%C"
SSH_MUX = f"-o ControlMaster=auto -o ControlPath={SSH_SOCKET} -o ControlPersist=120"
# -F /dev/null pins every option here: no ~/.ssh/config Host block,
# ProxyJump, or alternate identity can divert the install connection.
SSH_TRUST = (
    f"-i {SSH_KEY} -o IdentitiesOnly=yes -F /dev/null"
    f" -o UserKnownHostsFile={SSH_KNOWN_HOSTS} -o GlobalKnownHostsFile=/dev/null"
    " -o StrictHostKeyChecking=accept-new -o LogLevel=ERROR"
)
SSH_OPTIONS = f"{SSH_MUX} {SSH_TRUST}"
GHCR_BASE = "ghcr.io/outernet-foundation/placeframe-capture-tool"

# Stock L4T micro-B OTG gadget address — deterministic, kept verbatim.
BOX_IP = "192.168.55.1"
BOX_SSH_TARGET = f"user@{BOX_IP}"

DOCKER_DEB_BASE = "https://download.docker.com/linux/ubuntu/dists/jammy/pool/stable/arm64"
DOCKER_DEBS = [
    "containerd.io_2.2.2-1~ubuntu.22.04~jammy_arm64.deb",
    "docker-ce-cli_29.3.1-1~ubuntu.22.04~jammy_arm64.deb",
    "docker-ce_29.3.1-1~ubuntu.22.04~jammy_arm64.deb",
    "docker-buildx-plugin_0.33.0-1~ubuntu.22.04~jammy_arm64.deb",
    "docker-compose-plugin_5.1.1-1~ubuntu.22.04~jammy_arm64.deb",
]

REGISTRY_IMAGE = "registry@sha256:a3d8aaa63ed8681a604f1dea0aa03f100d5895b6a58ace528858a7b332415373"
REGISTRY_PORT = 5000

# The reachability probe polls for this long before concluding the box is
# absent at the gadget address. Gadget link bring-up is seconds-scale —
# driver bind and NetworkManager activation on the host, DHCP served by the
# box — and the window also covers a box that just booted (service start).
BOX_REACHABLE_PROBE_SECONDS = 30

SUDOERS_RULE = (
    "user ALL=(ALL) NOPASSWD: /usr/bin/dpkg, /usr/sbin/usermod, /usr/bin/nvidia-ctk,"
    " /usr/bin/systemctl, /usr/bin/docker, /usr/bin/tee, /usr/bin/install, /usr/sbin/ip"
)

# Brings the micro-B OTG port up as the CDC-ethernet gadget the install rides (stock L4T composite).
L4T_USB_DEVICE_MODE_UNIT = "nv-l4t-usb-device-mode.service"

# The stock gadget config; net_ipv4_defroute_router is the default-route knob.
L4T_USB_DEVICE_MODE_CONFIG = "/opt/nvidia/l4t-usb-device-mode/nv-l4t-usb-device-mode-config.sh"

APPLIANCE_DEFAULT_TARGET = "multi-user.target"

# System-level units installed by the stock JetPack desktop image that have
# no role on a placeframe appliance. gdm pulls in the entire GNOME session;
# fwupd / packagekit / snapd run unsolicited update + probe traffic;
# geoclue / accounts-daemon / ModemManager / upower are desktop-session
# auxiliaries; cups / bluetooth / whoopsie / apport / unattended-upgrades are
# generic Ubuntu defaults a headless box has no business running.
APPLIANCE_SYSTEM_UNITS_TO_MASK: tuple[str, ...] = (
    "gdm.service",
    "fwupd.service",
    "packagekit.service",
    "snapd.service",
    "geoclue.service",
    "accounts-daemon.service",
    "ModemManager.service",
    "upower.service",
    "cups.service",
    "cups-browsed.service",
    "bluetooth.service",
    "whoopsie.service",
    "apport.service",
    "unattended-upgrades.service",
)

# User-scope units that gnome-session spawns when a desktop user logs in.
APPLIANCE_USER_UNITS_TO_MASK: tuple[str, ...] = (
    "gvfs-udisks2-volume-monitor.service",
    "gvfs-mtp-volume-monitor.service",
    "gvfs-afc-volume-monitor.service",
    "gvfs-gphoto2-volume-monitor.service",
    "evolution-source-registry.service",
    "evolution-calendar-factory.service",
    "evolution-addressbook-factory.service",
    "gnome-software.service",
)

APPLIANCE_BANNER_TEXT = "Placeframe ZED Box - managed remotely, see install-zed.\n"
APPLIANCE_BANNER_PATHS: tuple[str, ...] = ("/etc/issue", "/etc/issue.net", "/etc/motd")
