ARG ZED_BASE_IMAGE
ARG ZED_DEVEL_IMAGE
ARG UV_BASE_IMAGE
FROM ${UV_BASE_IMAGE} AS uv
FROM ${ZED_DEVEL_IMAGE} AS zed-firmware
FROM ${ZED_BASE_IMAGE}

COPY --from=uv /usr/local/bin/uv /usr/local/bin/uvx /usr/local/bin/

# The runtime base carries no firmware files at all; the two ZEDX .isp sensor
# profiles ride over from the devel image so an offline camera open never
# needs the SDK's download path.
COPY --from=zed-firmware /usr/local/zed/firmware/ZEDX/ /usr/local/zed/firmware/ZEDX/

WORKDIR /app/zed

ENV \
    PYTHONUNBUFFERED=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    UV_COMPILE_BYTECODE=1 \
    UV_NO_INSTALLER_METADATA=1 \
    UV_LINK_MODE=copy \
    UV_PROJECT_ENVIRONMENT=/opt/uv/venv \
    VIRTUAL_ENV=/opt/uv/venv

# Stereolabs base images don't include Python 3.13
RUN uv python install 3.13

RUN uv venv $UV_PROJECT_ENVIRONMENT

# Download pyzed wheel matching the installed ZED SDK version.
# get_python_api.py downloads the wheel then tries to pip-install it (which fails
# in a uv venv since pip isn't present). We ignore its exit code and install with uv.
RUN uv pip install requests && \
    (uv run --python 3.13 /usr/local/zed/get_python_api.py || true) && \
    ls pyzed*.whl && \
    uv pip install pyzed*.whl && \
    uv pip uninstall requests

# Install git because the pylock resolves the placeframe packages from a git source.
RUN --mount=type=cache,target=/var/cache/apt,sharing=locked \
    --mount=type=cache,target=/var/lib/apt,sharing=locked \
    apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
    ca-certificates \
    git \
    && rm -rf /var/lib/apt/lists/*

# Install remaining dependencies from lock file
COPY workloads/zed-capture/pylock.toml ./pylock.toml
RUN --mount=type=cache,id=uvcache,sharing=locked,target=/root/.cache/uv \
    uv pip install -r pylock.toml

# Install source packages
COPY workloads/zed-capture /app/zed
RUN uv pip install --no-deps --no-sources \
    /app/zed

RUN uv pip check

COPY --chmod=0755 workloads/zed-capture/entrypoint.sh /usr/local/bin/entrypoint.sh

ENTRYPOINT ["/usr/local/bin/entrypoint.sh"]
