"""Resource limits for the local inference worker."""
import os
from threading import TIMEOUT_MAX


def positive_int(name, default):
    value = os.getenv(name, str(default))
    if not value.isdecimal() or int(value) < 1:
        raise ValueError(f"{name} must be a positive integer")
    return int(value)


MAX_CONCURRENT_CHECKS = positive_int("SCDC_AI_MAX_CONCURRENT_CHECKS", 1)
QUEUE_TIMEOUT_SECONDS = positive_int("SCDC_AI_QUEUE_TIMEOUT_SECONDS", 2)
if QUEUE_TIMEOUT_SECONDS > TIMEOUT_MAX:
    raise ValueError("SCDC_AI_QUEUE_TIMEOUT_SECONDS exceeds the system timeout limit")
