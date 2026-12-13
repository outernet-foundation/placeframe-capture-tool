from os import environ
from pathlib import Path

from placeframe_common.logging_config import configure_logging

_log_directory = Path(environ.get("ZED_LOG_DIR", "/var/log/zed-capture"))
LOG_FILE_NAME = "app.jsonl"
LOG_FILE_PATH = configure_logging(
    "zed-capture",
    instance_id=environ.get("ZED_BOX_ID"),
    log_file_path=_log_directory / LOG_FILE_NAME,
    uvicorn_logger_handlers=True,
)
