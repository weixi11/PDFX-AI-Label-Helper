from __future__ import annotations

import base64
import io

from PIL import Image


def image_to_data_url(image: Image.Image, max_side: int = 2048) -> str:
    working = image.copy()
    working.thumbnail((max_side, max_side), Image.Resampling.LANCZOS)
    buffer = io.BytesIO()
    working.save(buffer, format="PNG")
    encoded = base64.b64encode(buffer.getvalue()).decode("ascii")
    return f"data:image/png;base64,{encoded}"
