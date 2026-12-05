# 3D 표시용 표면 그림 (텍스처) 만들기: 설비·랙·차량
#
# 사용법 (저장소 폴더에서, Python 3 + Pillow):
#   python Tools/make_textures.py
# 결과: UnityApp/Assets/StreamingAssets/Textures/{machine,rack,vehicle}.png
#   각 그림은 1024×512. 왼쪽 절반 = 옆면 1칸, 오른쪽 절반 = 윗면 1칸 (위쪽 = 물체의 뒤쪽)
#   옆면은 물체 크기에 맞춰 가로로 여러 칸 반복해서 붙임 (이음매가 자연스럽게 이어지도록 그림)
#   화면에서는 요소 색을 살짝 곱해서 씀 → 기본 색은 밝은 회색 위주
import os
from PIL import Image, ImageDraw

S = 2                      # 2배로 그린 뒤 줄여서 테두리를 부드럽게
W, H = 1024 * S, 512 * S   # 그림 전체
R = 512 * S                # 한 칸 (정사각형)
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'UnityApp', 'Assets', 'StreamingAssets', 'Textures')


class Pane:
    """한 칸 (옆면 또는 윗면) 에 0~1 비율 좌표로 그리기"""

    def __init__(self, draw, x0):
        self.d = draw
        self.x0 = x0

    def box(self, x0, y0, x1, y1):
        return [self.x0 + x0 * R, y0 * R, self.x0 + x1 * R - 1, y1 * R - 1]

    def rect(self, x0, y0, x1, y1, fill, outline=None, width=0):
        self.d.rectangle(self.box(x0, y0, x1, y1), fill=fill, outline=outline, width=int(width * S))

    def ellipse(self, cx, cy, r, fill, outline=None, width=0):
        self.d.ellipse(self.box(cx - r, cy - r, cx + r, cy + r), fill=fill, outline=outline, width=int(width * S))

    def poly(self, pts, fill):
        self.d.polygon([(self.x0 + x * R, y * R) for x, y in pts], fill=fill)

    def vgrad(self, x0, y0, x1, y1, top, bottom):
        """세로 그라데이션 사각형"""
        n = max(1, int((y1 - y0) * R))
        for i in range(n):
            t = i / max(1, n - 1)
            c = tuple(int(top[k] + (bottom[k] - top[k]) * t) for k in range(3))
            y = y0 + (y1 - y0) * i / n
            self.rect(x0, y, x1, y + (y1 - y0) / n + 1 / R, c)


def rgb(h):
    h = h.lstrip('#')
    return tuple(int(h[i:i + 2], 16) for i in (0, 2, 4))


def save(img, name):
    os.makedirs(OUT, exist_ok=True)
    img = img.resize((W // S, H // S), Image.LANCZOS)
    path = os.path.join(OUT, name)
    img.save(path, optimize=True)
    print('저장:', os.path.normpath(path), os.path.getsize(path), 'bytes')


# ------------------------------------------------------------
# 설비 (공작기계 느낌): 옆면 = 밝은 외장 판 + 검은 받침 띠 + 세로 창 + 조작반, 윗면 = 열린 안쪽 (작업대·기둥·주축)
# ------------------------------------------------------------
def machine():
    img = Image.new('RGB', (W, H), rgb('#E6E9ED'))
    d = ImageDraw.Draw(img)
    side, top = Pane(d, 0), Pane(d, R)

    # 옆면
    side.vgrad(0, 0, 1, 0.86, rgb('#F1F3F5'), rgb('#DADEE3'))       # 외장 판
    side.rect(0, 0, 1, 0.035, rgb('#C9CED5'))                        # 윗 테두리
    side.rect(0, 0.035, 1, 0.042, rgb('#A9B0B8'))
    side.rect(0, 0, 0.008, 0.86, rgb('#B3BAC2'))                     # 칸 이음매 (좌우 끝)
    side.rect(0.992, 0, 1, 0.86, rgb('#B3BAC2'))
    side.rect(0.5, 0.05, 0.503, 0.86, rgb('#CCD1D7'))                # 판 이음매
    side.rect(0, 0.86, 1, 1, rgb('#2D3238'))                         # 받침 띠
    side.rect(0, 0.86, 1, 0.872, rgb('#4D545C'))
    for x in (0.12, 0.37, 0.62, 0.87):                               # 받침 발
        side.rect(x - 0.05, 0.93, x + 0.05, 1, rgb('#22262B'))
    # 세로 창 (문의 들여다보는 창)
    side.rect(0.10, 0.17, 0.36, 0.74, rgb('#8D97A2'))
    side.vgrad(0.115, 0.185, 0.345, 0.725, rgb('#3A4148'), rgb('#1E2227'))
    side.poly([(0.13, 0.30), (0.20, 0.20), (0.24, 0.20), (0.17, 0.30)], rgb('#4A525B'))   # 유리 반사
    side.rect(0.385, 0.40, 0.40, 0.52, rgb('#7D8792'))               # 손잡이
    # 조작반
    side.rect(0.60, 0.22, 0.86, 0.62, rgb('#C3C9D0'), rgb('#7A848F'), 3)
    side.rect(0.625, 0.25, 0.835, 0.40, rgb('#1C3443'))              # 화면
    side.rect(0.635, 0.26, 0.825, 0.29, rgb('#2F5873'))
    for i, c in enumerate(('#43A047', '#FDD835', '#E53935')):        # 버튼
        side.ellipse(0.66 + i * 0.07, 0.47, 0.022, rgb(c), rgb('#555D66'), 1)
    for i in range(4):
        for j in range(2):
            side.rect(0.64 + i * 0.05, 0.52 + j * 0.04, 0.675 + i * 0.05, 0.55 + j * 0.04, rgb('#8A939D'))
    side.rect(0.60, 0.68, 0.86, 0.71, rgb('#FFB300'))                # 주의 띠

    # 윗면 (위쪽 = 뒤)
    top.rect(0, 0, 1, 1, rgb('#E3E7EB'))                             # 벽 윗면 (둘레)
    top.rect(0.05, 0.05, 0.95, 0.95, rgb('#A9B0B8'))
    top.vgrad(0.06, 0.06, 0.94, 0.94, rgb('#3A4047'), rgb('#4A5159'))   # 안쪽 바닥
    top.rect(0.06, 0.06, 0.94, 0.10, rgb('#2C3136'))                 # 뒤 벽 그림자
    # 작업대 (T 홈)
    top.rect(0.14, 0.44, 0.86, 0.86, rgb('#545B63'))
    top.rect(0.16, 0.46, 0.84, 0.84, rgb('#737B84'))
    for k in range(7):
        y = 0.49 + k * 0.05
        top.rect(0.16, y, 0.84, y + 0.012, rgb('#4B5259'))
    # 기둥 + 주축 머리
    top.rect(0.36, 0.10, 0.64, 0.36, rgb('#C9CED4'))
    top.rect(0.58, 0.10, 0.64, 0.36, rgb('#AEB4BB'))
    top.rect(0.36, 0.33, 0.64, 0.36, rgb('#9AA1A9'))
    top.rect(0.41, 0.30, 0.59, 0.50, rgb('#5A626B'))
    top.ellipse(0.50, 0.42, 0.045, rgb('#2A2E33'), rgb('#8A939D'), 2)
    top.rect(0.10, 0.12, 0.28, 0.30, rgb('#5E666F'))                 # 공구 매거진
    top.ellipse(0.19, 0.21, 0.07, rgb('#3F454C'), rgb('#7A838D'), 2)
    save(img, 'machine.png')


# ------------------------------------------------------------
# 랙: 옆면 = 기둥 (밝은 색, 요소 색이 곱해짐) + 주황 보 + 짐 (상자·팔레트) 4단, 윗면 = 위에서 본 짐
# ------------------------------------------------------------
def rack():
    img = Image.new('RGB', (W, H), rgb('#3A3F45'))
    d = ImageDraw.Draw(img)
    side, top = Pane(d, 0), Pane(d, R)

    side.rect(0, 0, 1, 1, rgb('#2F343A'))                            # 안쪽 (어두움)
    levels = [0.97, 0.73, 0.49, 0.25]                                # 보 위치 (아래부터)
    for i, y in enumerate(levels):
        # 짐: 팔레트 + 상자 2개
        h = 0.17
        for x0, x1 in ((0.08, 0.47), (0.53, 0.92)):
            side.rect(x0, y - 0.035, x1, y - 0.02, rgb('#8D6E63'))   # 팔레트
            side.rect(x0 + 0.02, y - 0.035 - h, x1 - 0.02, y - 0.035, rgb('#C49A6C'), rgb('#9C7650'), 2)
            side.rect(x0 + 0.02, y - 0.035 - h * 0.55, x1 - 0.02, y - 0.035 - h * 0.48, rgb('#B08758'))  # 테이프
        side.rect(0, y - 0.02, 1, y + 0.02, rgb('#F57C00'))           # 보
        side.rect(0, y + 0.012, 1, y + 0.02, rgb('#C25F00'))
    side.rect(0, 0, 1, 0.02, rgb('#F57C00'))                         # 맨 위 보
    for x0, x1 in ((0, 0.045), (0.955, 1)):                          # 기둥 (칸 끝 = 이웃 칸과 공유)
        side.rect(x0, 0, x1, 1, rgb('#E3E8EC'))
        for k in range(32):
            yy = 0.015 + k * 0.031
            side.rect(x0 + 0.015, yy, x1 - 0.015, yy + 0.012, rgb('#8E979F'))

    # 윗면: 상자 윗면 2 × 2, 앞뒤 보, 네 귀 기둥
    top.rect(0, 0, 1, 1, rgb('#2F343A'))
    for x0, x1 in ((0.06, 0.48), (0.52, 0.94)):
        for y0, y1 in ((0.08, 0.48), (0.52, 0.92)):
            top.rect(x0, y0, x1, y1, rgb('#C9A272'), rgb('#9C7650'), 2)
            top.rect((x0 + x1) / 2 - 0.02, y0, (x0 + x1) / 2 + 0.02, y1, rgb('#B08758'))   # 테이프
    for y0, y1 in ((0, 0.04), (0.96, 1)):
        top.rect(0, y0, 1, y1, rgb('#F57C00'))
    for x0, y0 in ((0, 0), (0.955, 0), (0, 0.955), (0.955, 0.955)):
        top.rect(x0, y0, x0 + 0.045, y0 + 0.045, rgb('#E3E8EC'))
    save(img, 'rack.png')


# ------------------------------------------------------------
# 차량 (지게차·AGV·대차): 옆면 = 차체 + 창 + 바퀴 2개, 윗면 = 지붕 (보호 틀)
# ------------------------------------------------------------
def vehicle():
    img = Image.new('RGB', (W, H), rgb('#ECEFF1'))
    d = ImageDraw.Draw(img)
    side, top = Pane(d, 0), Pane(d, R)

    side.rect(0, 0, 1, 1, rgb('#ECEFF1'))
    side.vgrad(0, 0.35, 1, 0.80, rgb('#F4F6F7'), rgb('#D9DEE2'))     # 차체
    side.rect(0.45, 0.04, 0.95, 0.35, rgb('#5B6670'))                # 운전석 틀
    side.vgrad(0.49, 0.08, 0.91, 0.33, rgb('#3C4650'), rgb('#232A31'))   # 창
    side.rect(0, 0.0, 0.06, 0.80, rgb('#37474F'))                    # 앞 마스트 (어두움)
    side.rect(0, 0.80, 1, 0.88, rgb('#37474F'))                      # 아래 띠
    for k in range(10):                                              # 주의 줄무늬
        x = k * 0.1
        side.poly([(x, 0.80), (x + 0.05, 0.80), (x + 0.02, 0.88), (x - 0.03, 0.88)], rgb('#FBC02D'))
    for cx in (0.22, 0.78):                                          # 바퀴
        side.ellipse(cx, 0.84, 0.14, rgb('#212121'), rgb('#424242'), 3)
        side.ellipse(cx, 0.84, 0.06, rgb('#9E9E9E'), rgb('#616161'), 2)
    side.ellipse(0.12, 0.42, 0.03, rgb('#FFA000'))                   # 표시등

    # 윗면 (지붕 + 보호 틀)
    top.rect(0, 0, 1, 1, rgb('#D5DADF'))
    top.rect(0.04, 0.04, 0.96, 0.96, rgb('#E9ECEF'), rgb('#9AA3AC'), 3)
    top.rect(0.10, 0.12, 0.62, 0.88, rgb('#3E4851'))                 # 보호 틀 (지붕)
    for k in range(5):
        x = 0.14 + k * 0.1
        top.rect(x, 0.12, x + 0.03, 0.88, rgb('#76828D'))
    top.rect(0.70, 0.20, 0.92, 0.80, rgb('#B0B8C0'))                 # 기관 덮개
    top.rect(0.94, 0.30, 0.99, 0.70, rgb('#37474F'))                 # 포크 쪽
    save(img, 'vehicle.png')


if __name__ == '__main__':
    machine()
    rack()
    vehicle()
