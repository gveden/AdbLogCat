"""生成 AdbLogCat 应用图标：深色圆角底 + 绿色提示符 + adb 等宽字。

用法（在仓库根目录）：
    python tools/make-icon.py

产物：src/AdbLogCat.App/app.ico（多分辨率），以及 docs/assets/icon-preview.png 预览图。
"""

from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent
ICO_PATH = ROOT / "src" / "AdbLogCat.App" / "app.ico"
PREVIEW_PATH = ROOT / "docs" / "assets" / "icon-preview.png"

BG = (30, 30, 30, 255)
BORDER = (60, 60, 60, 255)
PROMPT_GREEN = (61, 220, 132, 255)   # Android 绿
TEXT_LIGHT = (232, 232, 232, 255)

FONT_CANDIDATES = [
    r"C:\Windows\Fonts\consolab.ttf",
    r"C:\Windows\Fonts\CascadiaMono.ttf",
    r"C:\Windows\Fonts\consola.ttf",
]


def load_font(size: int) -> ImageFont.FreeTypeFont:
    for candidate in FONT_CANDIDATES:
        if Path(candidate).exists():
            return ImageFont.truetype(candidate, size)
    return ImageFont.load_default(size)


def render(canvas: int) -> Image.Image:
    image = Image.new("RGBA", (canvas, canvas), (0, 0, 0, 0))
    draw = ImageDraw.Draw(image)

    radius = int(canvas * 0.22)
    draw.rounded_rectangle(
        [0, 0, canvas - 1, canvas - 1],
        radius=radius,
        fill=BG,
        outline=BORDER,
        width=max(2, int(canvas * 0.012)),
    )

    prompt, word = ">", "adb"

    # 小尺寸做简化：16px 只留 adb，24–32px 留 "> adb"；光标块只在 ≥48px 出现
    if canvas <= 16:
        prompt, word = "", "adb"
        target_width = canvas * 0.90
    elif canvas <= 32:
        target_width = canvas * 0.84
    else:
        target_width = canvas * 0.70

    show_cursor = canvas >= 48
    base_font = int(canvas * 0.42)
    scale = 1.0

    # 自适应：量出总宽，超了就整体缩小重试
    for _ in range(5):
        font = load_font(max(6, int(base_font * scale)))
        gap = canvas * 0.042 * scale
        cursor_w = canvas * 0.070 * scale
        cursor_h = canvas * 0.24 * scale

        prompt_w, prompt_h = measure(draw, prompt, font) if prompt else (0, 0)
        word_w, word_h = measure(draw, word, font)
        total_w = prompt_w + (gap if prompt else 0) + word_w + (gap + cursor_w if show_cursor else 0)

        if total_w <= target_width:
            break
        scale *= (target_width / total_w) * 0.97

    start_x = (canvas - total_w) / 2
    center_y = canvas / 2

    if prompt:
        draw.text((start_x, center_y - prompt_h / 2), prompt, font=font, fill=PROMPT_GREEN)

    word_x = start_x + prompt_w + (gap if prompt else 0)
    draw.text((word_x, center_y - word_h / 2), word, font=font, fill=TEXT_LIGHT)

    if show_cursor:
        cursor_x = word_x + word_w + gap
        draw.rounded_rectangle(
            [cursor_x, center_y - cursor_h / 2, cursor_x + cursor_w, center_y + cursor_h / 2],
            radius=max(2, int(canvas * 0.008)),
            fill=PROMPT_GREEN,
        )

    return image


def measure(draw: ImageDraw.ImageDraw, text: str, font) -> tuple[float, float]:
    box = draw.textbbox((0, 0), text, font=font)
    return box[2] - box[0], box[3] - box[1]


def main() -> None:
    sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]

    # 每个尺寸单独渲染，小图标才清晰（不是把大图缩小）
    frames = [render(256)] + [render(size) for size, _ in sizes[1:]]

    frames[0].save(
        ICO_PATH,
        format="ICO",
        sizes=sizes,
        append_images=frames[1:],
    )

    PREVIEW_PATH.parent.mkdir(parents=True, exist_ok=True)
    frames[0].save(PREVIEW_PATH)

    print(f"icon  -> {ICO_PATH} ({ICO_PATH.stat().st_size} bytes)")
    print(f"preview -> {PREVIEW_PATH}")


if __name__ == "__main__":
    main()
