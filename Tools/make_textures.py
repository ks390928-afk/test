# 3D 표시용 표면 그림 (텍스처) 만들기: 설비·랙·차량
#
# 사용법 (저장소 폴더에서, Python 3 + Pillow):
#   python Tools/make_textures.py
# 결과: UnityApp/Assets/StreamingAssets/Textures/{machine,rack,vehicle}.png
#   각 그림은 2048×512 = 512×512 칸 4개: 정면 | 옆면 | 뒷면 | 윗면 (윗면 그림의 위쪽 = 물체의 뒤쪽)
#   어느 변이 정면인지는 SurfaceLook.cs 참조 (가장 긴 변 = 정면, 그 반대 = 뒷면, 나머지 = 옆면. 차량은 짧은 변이 정면·뒷면)
#   면은 물체 크기에 맞춰 가로로 여러 칸 반복해서 붙임 (이음매가 자연스럽게 이어지도록 그림)
#   화면에서는 요소 색을 살짝 곱해서 씀 → 기본 색은 밝은 회색 위주
import os
from PIL import Image, ImageDraw

S = 2                      # 2배로 그린 뒤 줄여서 테두리를 부드럽게
W, H = 2048 * S, 512 * S   # 그림 전체 (칸 4개)
R = 512 * S                # 한 칸 (정사각형)
OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'UnityApp', 'Assets', 'StreamingAssets', 'Textures')


class Pane:
    """한 칸 (정면·옆면·뒷면·윗면) 에 0~1 비율 좌표로 그리기 (index = 칸 번호)"""

    def __init__(self, draw, index):
        self.d = draw
        self.x0 = index * R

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


def panes(img):
    d = ImageDraw.Draw(img)
    return [Pane(d, i) for i in range(4)]


def save(img, name):
    os.makedirs(OUT, exist_ok=True)
    img = img.resize((W // S, H // S), Image.LANCZOS)
    path = os.path.join(OUT, name)
    img.save(path, optimize=True)
    print('저장:', os.path.normpath(path), os.path.getsize(path), 'bytes')


# ------------------------------------------------------------
# 설비 (공작기계 느낌, 사용자가 보내 준 4방향 그림 참고)
#   정면 = 왼쪽 큰 판 + 가운데 미닫이 문 (정사각 창) + 오른쪽 조작반 + 위로 솟은 기둥 + 검은 받침
#   옆면 = 흰 외장 + 작은 창 + 위쪽 기둥 + 아래 받침·서랍장
#   뒷면 = 왼쪽 판 + 가운데 어두운 기계부 (주름 덮개) + 오른쪽 높은 판 (세로 창) + 받침
#   윗면 = 열린 안쪽 (작업대·기둥·주축)
# ------------------------------------------------------------
PANEL_T, PANEL_B = rgb('#F2F4F6'), rgb('#DCE0E5')   # 흰 외장 (위 → 아래)
RECESS = rgb('#AEB5BD')                             # 몸체 위의 들어간 부분 (실제로는 하늘)
DARK, DARK2, BASE = rgb('#4A5058'), rgb('#3A3F46'), rgb('#2B2F35')
COLUMN = rgb('#D3D8DD')


def base_band(p, y=0.88, feet=(0.10, 0.37, 0.63, 0.90)):
    """아래 검은 받침 띠 + 발"""
    p.rect(0, y, 1, 1, BASE)
    p.rect(0, y, 1, y + 0.012, rgb('#5A616A'))
    for x in feet:
        p.rect(x - 0.045, 0.95, x + 0.045, 1, rgb('#1F2226'))
        p.rect(x - 0.03, 0.955, x + 0.03, 0.97, rgb('#8A929B'))


def column_top(p, x0, x1, y1):
    """몸체 위로 솟은 기둥 (밝은 회색 + 그늘)"""
    p.rect(x0, 0, x1, y1, COLUMN)
    p.rect(x1 - (x1 - x0) * 0.18, 0, x1, y1, rgb('#B9C0C7'))
    p.rect(x0, 0, x1, 0.012, rgb('#E9ECEF'))


def machine():
    img = Image.new('RGB', (W, H), RECESS)
    front, side, back, top = panes(img)

    # ---- 정면 ----
    p = front
    p.rect(0, 0, 1, 0.18, RECESS)
    p.vgrad(0.34, 0.06, 0.80, 0.88, rgb('#525962'), rgb('#3C4249'))   # 가운데 어두운 틀
    column_top(p, 0.45, 0.62, 0.30)
    p.vgrad(0.0, 0.14, 0.34, 0.88, PANEL_T, PANEL_B)                   # 왼쪽 큰 판
    p.rect(0.33, 0.14, 0.345, 0.88, rgb('#B4BBC3'))
    p.vgrad(0.39, 0.32, 0.75, 0.88, rgb('#E4E7EB'), rgb('#CDD2D8'))   # 미닫이 문
    p.rect(0.45, 0.40, 0.69, 0.66, rgb('#2F353B'))                     # 정사각 창
    p.vgrad(0.465, 0.415, 0.675, 0.645, rgb('#9AA4AE'), rgb('#6F7983'))
    p.poly([(0.48, 0.52), (0.55, 0.43), (0.59, 0.43), (0.52, 0.52)], rgb('#B7C0C9'))   # 유리 반사
    p.rect(0.70, 0.50, 0.715, 0.66, rgb('#7D8792'))                    # 손잡이
    p.vgrad(0.80, 0.18, 1.0, 0.88, PANEL_T, PANEL_B)                   # 오른쪽 판
    p.rect(0.82, 0.46, 0.98, 0.82, rgb('#3B4148'), rgb('#22262B'), 2)  # 조작반
    p.rect(0.84, 0.49, 0.96, 0.60, rgb('#1C3443'))                     # 화면
    p.rect(0.845, 0.495, 0.955, 0.52, rgb('#3A6A88'))
    for i in range(3):
        for j in range(3):
            p.rect(0.845 + i * 0.04, 0.64 + j * 0.045, 0.87 + i * 0.04, 0.665 + j * 0.045, rgb('#9AA3AD'))
    p.ellipse(0.94, 0.78, 0.014, rgb('#E53935'))                       # 비상 정지
    base_band(p)
    p.rect(0.0, 0.875, 1, 0.885, rgb('#C9CED4'))                       # 받침 위 밝은 선

    # ---- 옆면 ----
    p = side
    p.rect(0, 0, 1, 0.22, RECESS)
    column_top(p, 0.56, 0.74, 0.24)
    p.vgrad(0, 0.20, 1, 0.80, PANEL_T, PANEL_B)                        # 흰 외장
    p.rect(0, 0.20, 1, 0.21, rgb('#C3C9D0'))
    p.rect(0.48, 0.21, 0.487, 0.80, rgb('#C7CCD2'))                    # 판 이음매
    p.rect(0.0, 0.21, 0.008, 0.80, rgb('#B3BAC2'))
    p.rect(0.992, 0.21, 1, 0.80, rgb('#B3BAC2'))
    p.rect(0.60, 0.36, 0.72, 0.58, rgb('#5D646D'))                     # 작은 창
    p.vgrad(0.61, 0.37, 0.71, 0.57, rgb('#7C858F'), rgb('#59616A'))
    p.rect(0.0, 0.80, 1, 0.88, DARK2)                                  # 아래 띠
    p.rect(0.56, 0.68, 0.96, 0.88, DARK)                               # 서랍장
    p.rect(0.58, 0.70, 0.94, 0.78, rgb('#555C64'))
    p.rect(0.58, 0.80, 0.94, 0.86, rgb('#555C64'))
    p.rect(0.72, 0.735, 0.80, 0.745, rgb('#8A939D'))                   # 손잡이
    p.rect(0.72, 0.825, 0.80, 0.835, rgb('#8A939D'))
    base_band(p)

    # ---- 뒷면 ----
    p = back
    p.rect(0, 0, 1, 0.10, RECESS)
    column_top(p, 0.26, 0.44, 0.14)
    p.vgrad(0.0, 0.10, 0.14, 0.88, PANEL_T, PANEL_B)                   # 왼쪽 판
    p.vgrad(0.14, 0.12, 0.62, 0.88, rgb('#4E555D'), rgb('#3A4047'))   # 가운데 기계부
    for k in range(9):                                                 # 주름 덮개
        y = 0.16 + k * 0.03
        p.rect(0.18, y, 0.58, y + 0.012, rgb('#727A83'))
    p.rect(0.20, 0.50, 0.40, 0.76, rgb('#5E666F'), rgb('#2E3338'), 2)  # 전동기 덮개
    p.rect(0.44, 0.56, 0.58, 0.84, rgb('#353A40'))
    p.vgrad(0.62, 0.02, 1.0, 0.88, PANEL_T, PANEL_B)                   # 오른쪽 높은 판
    p.rect(0.62, 0.02, 0.635, 0.88, rgb('#B4BBC3'))
    p.rect(0.74, 0.24, 0.88, 0.70, rgb('#A9B1B9'))                     # 세로 창
    p.vgrad(0.75, 0.25, 0.87, 0.69, rgb('#D9DEE3'), rgb('#BCC3CA'))
    base_band(p)
    for x0 in (0.18, 0.40):                                            # 받침 계단
        p.rect(x0, 0.80, x0 + 0.16, 0.88, DARK)

    # ---- 윗면 (위쪽 = 뒤) ----
    p = top
    p.rect(0, 0, 1, 1, rgb('#E3E7EB'))                                 # 벽 윗면 (둘레)
    p.rect(0.05, 0.05, 0.95, 0.95, rgb('#A9B0B8'))
    p.vgrad(0.06, 0.06, 0.94, 0.94, rgb('#3A4047'), rgb('#4A5159'))   # 안쪽 바닥
    p.rect(0.06, 0.06, 0.94, 0.10, rgb('#2C3136'))                     # 뒤 벽 그림자
    p.rect(0.14, 0.44, 0.86, 0.86, rgb('#545B63'))                     # 작업대 (T 홈)
    p.rect(0.16, 0.46, 0.84, 0.84, rgb('#737B84'))
    for k in range(7):
        y = 0.49 + k * 0.05
        p.rect(0.16, y, 0.84, y + 0.012, rgb('#4B5259'))
    p.rect(0.36, 0.10, 0.64, 0.36, rgb('#C9CED4'))                     # 기둥 + 주축 머리
    p.rect(0.58, 0.10, 0.64, 0.36, rgb('#AEB4BB'))
    p.rect(0.36, 0.33, 0.64, 0.36, rgb('#9AA1A9'))
    p.rect(0.41, 0.30, 0.59, 0.50, rgb('#5A626B'))
    p.ellipse(0.50, 0.42, 0.045, rgb('#2A2E33'), rgb('#8A939D'), 2)
    p.rect(0.10, 0.12, 0.28, 0.30, rgb('#5E666F'))                     # 공구 매거진
    p.ellipse(0.19, 0.21, 0.07, rgb('#3F454C'), rgb('#7A838D'), 2)
    save(img, 'machine.png')


# ------------------------------------------------------------
# 랙: 정면·뒷면 = 기둥 (밝은 색, 요소 색이 곱해짐) + 주황 보 + 짐 (상자·팔레트) 4단
#     옆면 = 끝 틀 (기둥 2개 + 사선 가새), 윗면 = 위에서 본 짐
# ------------------------------------------------------------
def rack():
    img = Image.new('RGB', (W, H), rgb('#2F343A'))
    front, side, back, top = panes(img)

    for p in (front, back):
        p.rect(0, 0, 1, 1, rgb('#2F343A'))                           # 안쪽 (어두움)
        for y in (0.97, 0.73, 0.49, 0.25):                           # 보 위치 (아래부터)
            h = 0.17
            for x0, x1 in ((0.08, 0.47), (0.53, 0.92)):              # 짐: 팔레트 + 상자 2개
                p.rect(x0, y - 0.035, x1, y - 0.02, rgb('#8D6E63'))
                p.rect(x0 + 0.02, y - 0.035 - h, x1 - 0.02, y - 0.035, rgb('#C49A6C'), rgb('#9C7650'), 2)
                p.rect(x0 + 0.02, y - 0.035 - h * 0.55, x1 - 0.02, y - 0.035 - h * 0.48, rgb('#B08758'))
            p.rect(0, y - 0.02, 1, y + 0.02, rgb('#F57C00'))          # 보
            p.rect(0, y + 0.012, 1, y + 0.02, rgb('#C25F00'))
        p.rect(0, 0, 1, 0.02, rgb('#F57C00'))                        # 맨 위 보
        upright(p, 0, 0.045)
        upright(p, 0.955, 1)

    # 옆면: 끝 틀
    p = side
    p.rect(0, 0, 1, 1, rgb('#353A40'))
    for x0, y0, x1, y1 in ((0.10, 0.97, 0.90, 0.73), (0.90, 0.73, 0.10, 0.49), (0.10, 0.49, 0.90, 0.25), (0.90, 0.25, 0.10, 0.02)):
        p.d.line([(p.x0 + x0 * R, y0 * R), (p.x0 + x1 * R, y1 * R)], fill=rgb('#C7CDD3'), width=int(10 * S))
    for y in (0.97, 0.73, 0.49, 0.25, 0.02):
        p.rect(0.06, y - 0.012, 0.94, y + 0.012, rgb('#C7CDD3'))      # 가로 가새
        p.rect(0.0, y - 0.02, 0.10, y + 0.02, rgb('#F57C00'))          # 보 끝
        p.rect(0.90, y - 0.02, 1.0, y + 0.02, rgb('#F57C00'))
    upright(p, 0.0, 0.10)
    upright(p, 0.90, 1.0)

    # 윗면: 상자 윗면 2 × 2, 앞뒤 보, 네 귀 기둥
    p = top
    p.rect(0, 0, 1, 1, rgb('#2F343A'))
    for x0, x1 in ((0.06, 0.48), (0.52, 0.94)):
        for y0, y1 in ((0.08, 0.48), (0.52, 0.92)):
            p.rect(x0, y0, x1, y1, rgb('#C9A272'), rgb('#9C7650'), 2)
            p.rect((x0 + x1) / 2 - 0.02, y0, (x0 + x1) / 2 + 0.02, y1, rgb('#B08758'))   # 테이프
    for y0, y1 in ((0, 0.04), (0.96, 1)):
        p.rect(0, y0, 1, y1, rgb('#F57C00'))
    for x0, y0 in ((0, 0), (0.955, 0), (0, 0.955), (0.955, 0.955)):
        p.rect(x0, y0, x0 + 0.045, y0 + 0.045, rgb('#E3E8EC'))
    save(img, 'rack.png')


def upright(p, x0, x1):
    """랙 기둥 (구멍 줄)"""
    p.rect(x0, 0, x1, 1, rgb('#E3E8EC'))
    w = x1 - x0
    for k in range(32):
        yy = 0.015 + k * 0.031
        p.rect(x0 + w * 0.33, yy, x1 - w * 0.33, yy + 0.012, rgb('#8E979F'))


# ------------------------------------------------------------
# 차량 (지게차·AGV·대차): 옆면 = 차체 + 창 + 바퀴 2개, 정면 = 마스트 + 포크, 뒷면 = 균형추 + 등, 윗면 = 지붕 (보호 틀)
# ------------------------------------------------------------
def wheel(p, cx, cy, r):
    p.ellipse(cx, cy, r, rgb('#212121'), rgb('#424242'), 3)
    p.ellipse(cx, cy, r * 0.43, rgb('#9E9E9E'), rgb('#616161'), 2)


def vehicle():
    img = Image.new('RGB', (W, H), rgb('#ECEFF1'))
    front, side, back, top = panes(img)

    # 옆면
    p = side
    p.rect(0, 0, 1, 1, rgb('#ECEFF1'))
    p.vgrad(0, 0.35, 1, 0.80, rgb('#F4F6F7'), rgb('#D9DEE2'))        # 차체
    p.rect(0.45, 0.04, 0.95, 0.35, rgb('#5B6670'))                   # 운전석 틀
    p.vgrad(0.49, 0.08, 0.91, 0.33, rgb('#3C4650'), rgb('#232A31'))  # 창
    p.rect(0, 0.0, 0.06, 0.80, rgb('#37474F'))                       # 앞 마스트 (어두움)
    p.rect(0, 0.80, 1, 0.88, rgb('#37474F'))                         # 아래 띠
    for k in range(10):                                              # 주의 줄무늬
        x = k * 0.1
        p.poly([(x, 0.80), (x + 0.05, 0.80), (x + 0.02, 0.88), (x - 0.03, 0.88)], rgb('#FBC02D'))
    for cx in (0.22, 0.78):
        wheel(p, cx, 0.84, 0.14)
    p.ellipse(0.12, 0.42, 0.03, rgb('#FFA000'))                      # 표시등

    # 정면 (포크 쪽)
    p = front
    p.rect(0, 0, 1, 1, rgb('#ECEFF1'))
    p.rect(0.04, 0.04, 0.96, 0.10, rgb('#37474F'))                   # 보호 틀 위
    p.vgrad(0.14, 0.12, 0.86, 0.40, rgb('#3C4650'), rgb('#232A31'))  # 앞 창
    p.vgrad(0.06, 0.40, 0.94, 0.80, rgb('#F4F6F7'), rgb('#D9DEE2'))  # 차체
    for x in (0.28, 0.64):                                           # 마스트
        p.rect(x, 0.0, x + 0.08, 0.90, rgb('#37474F'))
    p.rect(0.22, 0.62, 0.78, 0.70, rgb('#455A64'))                   # 포크 받침
    for x in (0.33, 0.61):                                           # 포크
        p.rect(x, 0.70, x + 0.06, 0.97, rgb('#263238'))
    for cx in (0.10, 0.90):
        wheel(p, cx, 0.86, 0.10)
    p.ellipse(0.16, 0.48, 0.03, rgb('#FFF59D'))                      # 앞등
    p.ellipse(0.84, 0.48, 0.03, rgb('#FFF59D'))

    # 뒷면 (균형추)
    p = back
    p.rect(0, 0, 1, 1, rgb('#ECEFF1'))
    p.rect(0.04, 0.04, 0.96, 0.10, rgb('#37474F'))                   # 보호 틀 위
    for x in (0.06, 0.88):                                           # 보호 틀 기둥
        p.rect(x, 0.04, x + 0.06, 0.45, rgb('#37474F'))
    p.vgrad(0.14, 0.14, 0.86, 0.42, rgb('#56636E'), rgb('#3C4650'))  # 뒤 창
    p.vgrad(0.04, 0.42, 0.96, 0.84, rgb('#5D6B76'), rgb('#3E4A54'))  # 균형추
    p.rect(0.04, 0.42, 0.96, 0.45, rgb('#76848F'))
    for x in (0.08, 0.84):                                           # 뒷등
        p.rect(x, 0.50, x + 0.08, 0.58, rgb('#E53935'))
        p.rect(x, 0.59, x + 0.08, 0.63, rgb('#FFA000'))
    p.rect(0.40, 0.70, 0.60, 0.74, rgb('#2B333A'))                   # 견인 고리
    for k in range(10):                                              # 주의 줄무늬
        x = k * 0.1
        p.poly([(x, 0.84), (x + 0.05, 0.84), (x + 0.02, 0.90), (x - 0.03, 0.90)], rgb('#FBC02D'))
    for cx in (0.12, 0.88):
        wheel(p, cx, 0.88, 0.10)

    # 윗면 (지붕 + 보호 틀)
    p = top
    p.rect(0, 0, 1, 1, rgb('#D5DADF'))
    p.rect(0.04, 0.04, 0.96, 0.96, rgb('#E9ECEF'), rgb('#9AA3AC'), 3)
    p.rect(0.10, 0.12, 0.62, 0.88, rgb('#3E4851'))                   # 보호 틀 (지붕)
    for k in range(5):
        x = 0.14 + k * 0.1
        p.rect(x, 0.12, x + 0.03, 0.88, rgb('#76828D'))
    p.rect(0.70, 0.20, 0.92, 0.80, rgb('#B0B8C0'))                   # 기관 덮개
    p.rect(0.94, 0.30, 0.99, 0.70, rgb('#37474F'))                   # 포크 쪽
    save(img, 'vehicle.png')


if __name__ == '__main__':
    machine()
    rack()
    vehicle()
