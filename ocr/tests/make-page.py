"""Makes page.gray.gz: width and height as two 32-bit numbers, then one byte for each pixel. The text is made up."""
import gzip, struct
from PIL import Image, ImageDraw, ImageFont

page = Image.new("L", (1000, 640), 255)
draw = ImageDraw.Draw(page)
for y, size, text in [(40, 44, "設備清冊"), (140, 28, "項目一 筆記型電腦 數量 4 序號 P037"), (200, 28, "項目二 印表機 數量 2 序號 P085"),
                      (300, 28, "請於收到後三日內確認內容是否正確。"), (360, 28, "Please check the list and reply by Friday.")]:
    draw.text((80, y), text, fill=20, font=ImageFont.truetype("/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc", size))
with open("page.gray.gz", "wb") as file:
    file.write(gzip.compress(struct.pack("<II", *page.size) + page.tobytes(), 9, mtime=0))
