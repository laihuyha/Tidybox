---
name: Tidybox
description: Bàn điều khiển local cho 5 hộp thư Gmail; giao diện data-terminal, dày thông tin, màu chỉ dành cho tài khoản.
colors:
  ground: "#f5f5f6"
  surface: "#ffffff"
  raised: "#f0f0f2"
  border: "#e3e3e6"
  rule: "#ededf0"
  line-strong: "#d4d4d8"
  control: "#8f9198"
  text: "#161618"
  muted: "#616369"
  on-ink: "#ffffff"
  neg-ink: "#b42318"
  neg-bg: "#fdf1f0"
  neg-edge: "#f6c9c4"
  warn-ink: "#8a4a06"
  warn-bg: "#fdf6e3"
  warn-edge: "#f0d38b"
  slot-0: "#0b5bae"
  slot-1: "#10a49e"
  slot-2: "#406113"
  slot-3: "#941862"
  slot-4: "#ab6aea"
  dark-ground: "#171719"
  dark-surface: "#131217"
  dark-raised: "#212023"
  dark-border: "#26262a"
  dark-rule: "#1d1c21"
  dark-line-strong: "#3a3a3e"
  dark-control: "#64646b"
  dark-text: "#f2f2f3"
  dark-muted: "#8f9197"
  dark-on-ink: "#131217"
  dark-neg-ink: "#f07185"
  dark-neg-bg: "#2c1a20"
  dark-neg-edge: "#5a2430"
  dark-warn-ink: "#d9a441"
  dark-warn-bg: "#2a2416"
  dark-warn-edge: "#5a4519"
  dark-slot-0: "#2863ab"
  dark-slot-1: "#30b4ad"
  dark-slot-2: "#4a710a"
  dark-slot-3: "#b32779"
  dark-slot-4: "#ba7afb"
typography:
  title:
    fontFamily: "Public Sans Variable, system-ui, sans-serif"
    fontSize: "26px"
    fontWeight: 600
    lineHeight: "32px"
    letterSpacing: "-0.015em"
  section:
    fontFamily: "Public Sans Variable, system-ui, sans-serif"
    fontSize: "16px"
    fontWeight: 600
    lineHeight: "24px"
  body:
    fontFamily: "Public Sans Variable, system-ui, sans-serif"
    fontSize: "13px"
    fontWeight: 400
    lineHeight: "20px"
    fontFeature: "tnum"
  label:
    fontFamily: "Public Sans Variable, system-ui, sans-serif"
    fontSize: "12px"
    fontWeight: 500
    lineHeight: "16px"
  mono:
    fontFamily: "ui-monospace, Cascadia Mono, Consolas, monospace"
    fontSize: "12px"
    lineHeight: "18px"
rounded:
  small: "4px"
  card: "6px"
  field: "6px"
  rail-item: "8px"
  pill: "11px"
  control: "999px"
spacing:
  gap: "16px"
  pad: "20px"
  rail-width: "56px"
  control-height: "32px"
  page-x: "32px"
  page-max: "1440px"
components:
  button:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.control}"
    height: "{spacing.control-height}"
    padding: "0 14px"
  button-hover:
    backgroundColor: "{colors.raised}"
  button-primary:
    backgroundColor: "{colors.text}"
    textColor: "{colors.on-ink}"
    rounded: "{rounded.control}"
    height: "{spacing.control-height}"
    padding: "0 14px"
  button-danger:
    backgroundColor: "{colors.neg-bg}"
    textColor: "{colors.neg-ink}"
    rounded: "{rounded.control}"
    height: "{spacing.control-height}"
  field:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.text}"
    rounded: "{rounded.field}"
    height: "{spacing.control-height}"
    padding: "6px 10px"
  filter-active:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.text}"
    rounded: "{rounded.small}"
    height: "30px"
    padding: "0 8px"
  account-dot:
    rounded: "{rounded.control}"
    size: "10px"
  label-chip:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.text}"
    rounded: "{rounded.small}"
    padding: "1px 8px"
  tag:
    backgroundColor: "{colors.raised}"
    textColor: "{colors.muted}"
    typography: "{typography.label}"
    rounded: "{rounded.pill}"
    padding: "1px 8px"
  pill-negative:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.neg-ink}"
    rounded: "{rounded.pill}"
    padding: "1px 9px 1px 7px"
  pill-warning:
    backgroundColor: "{colors.surface}"
    textColor: "{colors.warn-ink}"
    rounded: "{rounded.pill}"
    padding: "1px 9px 1px 7px"
  toast:
    backgroundColor: "{colors.text}"
    textColor: "{colors.on-ink}"
    rounded: "{rounded.card}"
    padding: "8px 8px 8px 14px"
  rail-item:
    textColor: "{colors.muted}"
    rounded: "{rounded.rail-item}"
    size: "40px"
---

# Design System: Tidybox

Nguồn sự thật: `src/Tidybox/ClientApp/src/app.css` và các `.tsx` cùng thư mục. Frontmatter ghi theme Sáng (`light`) và Tối (`dark-*`); bốn theme còn lại ở bảng mục Colors.

## Overview

**Creative North Star: "The Data Terminal"**

Một bàn điều khiển đọc nhanh, không phải trình đọc thư. Nền trung tính, chữ 13px, dòng 28–44px, số căn phải bằng `tabular-nums`. Không có màu nhấn thương hiệu: "chọn" được vẽ bằng màu chữ (ink), còn màu chỉ để phân biệt 5 tài khoản và hai trạng thái lỗi.

Phẳng, viền mảnh 1px, bo nhỏ; nút bo tròn hẳn. Không gradient, không glow, không chấm nhấp nháy. Chỉ desktop, khổ 1280–1920.

**Key Characteristics:**
- Thanh icon 56px bên trái + vùng trang tối đa 1440px.
- Ink (= `--text`) là màu "đang chọn" và màu nút chính; không có accent riêng.
- Màu chỉ nằm trên chấm tài khoản và trạng thái đỏ/hổ phách.
- 6 theme, mọi theme khai cùng một bộ token.
- Chữ tiếng Việt có dấu, không emoji, icon SVG nét 1.75.

## Colors

Thang xám trung tính cho mọi bề mặt; ink cho hành động và chọn; màu tài khoản và hai màu trạng thái là màu duy nhất trên màn.

### Primary
- **Ink** (`--ink: var(--text)`): nút `primary`, toast, tooltip, badge, vạch chọn 1px, focus ring, `accent-color`. Chữ trên ink dùng `--on-ink`.

### Neutral
- **Ground / Surface / Raised**: nền trang / thẻ, cột, menu / hover, dòng đang chọn, khối trích dẫn, dòng chi tiết.
- **Border / Rule / Line-strong / Control**: viền thẻ và cột / kẻ giữa các dòng / viền nút / viền ô nhập, select, công tắc.
- **Text / Muted**: chữ chính / chữ phụ, nhãn cột, số đếm.

### Trạng thái
- **Neg** (`--neg-ink/bg/edge`): đỏ.
- **Warn** (`--warn-ink/bg/edge`): hổ phách.
- Thông báo tạm dừng (luật dừng ở tài khoản nào đó) là trung tính: `.notice.hold` viền `--border`, nền `--surface`, chữ `--text`, icon pause; dòng meta đầu màn Luật dùng `.hold-text` chữ `--text`.

### Màu tài khoản (`--slot-0`…`--slot-4`)
Gán bởi `accountSlots()` trong `ui.tsx`: sắp tài khoản theo thời điểm kết nối (`connectedAtUtc`, rồi id), slot = vị trí `% 5`. Nối thêm tài khoản không đổi màu tài khoản cũ. Không băm, nên 5 tài khoản không trùng màu và giữ một màu trên mọi màn. Lớp `.slot-N` đặt `--acc`; `AccountDot` vẽ chấm tròn 10px nền `var(--acc, var(--muted))` (chưa có slot thì xám). Bộ màu đã đo ΔE mọi cặp (thường và mù màu) trên nền thẻ của từng theme.

### Bốn theme ngoài frontmatter
`system` không đặt `data-theme`, dùng `light-dark()` theo hệ điều hành. Theme chọn ở menu Giao diện chân thanh icon, lưu `localStorage['tidybox.theme']`.

| Token | paper "Giấy ấm" | navy "Xanh đêm" | contrast "Tương phản cao" |
|---|---|---|---|
| color-scheme | light | dark | light |
| ground | #f2eee5 | #0f1623 | #ffffff |
| surface | #fbf9f4 | #0b111c | #ffffff |
| raised | #efeae0 | #182131 | #ebebeb |
| border | #e0d9cb | #222c3d | #4a4a4a |
| rule | #e9e3d7 | #161f2d | #767676 |
| line-strong | #d2cab9 | #34415a | #4a4a4a |
| control | #8c8577 | #5f6d86 | #000000 |
| text | #1f1b16 | #e9eef6 | #000000 |
| muted | #5f584d | #8e9ab0 | #333333 |
| on-ink | #fbf9f4 | #0b111c | #ffffff |
| neg ink/bg/edge | #a8241a / #f9ece6 / #efc6bb | #f27a8c / #2b1622 / #5c2536 | #9b1c12 / #ffffff / #9b1c12 |
| warn ink/bg/edge | #7f4508 / #f8efd9 / #e6cf91 | #e0ad4d / #262316 / #574719 | #6b3a00 / #ffffff / #6b3a00 |
| slot 0–4 | #0c54a0 #119ba7 #406113 #912061 #a362e2 | bộ tối (`dark-slot-*`) | bộ sáng (`slot-*`) |
| shadow | như sáng | như tối | `none`; overlay = `0 0 0 2px #000000`; focus 3px |

### Named Rules
**The Account Colour Rule.** Màu tài khoản chỉ nằm trên chấm hoặc dấu nhỏ, không tô nền hay chữ. Tên/email tài khoản luôn đứng cạnh chấm, chữ màu thường.

**The Reserved Status Rule.** Đỏ chỉ cho "Cần kết nối lại". Hổ phách chỉ cho "Chưa đồng bộ được" và "Hở". Trạng thái ổn là chữ xám + icon check, không xanh lá. Mọi trạng thái có icon và chữ.

**The Ink Selection Rule.** Đang chọn = một vạch 1px màu ink: mép phải mục thanh icon, inset trái của bộ lọc và mục theme, gạch dưới tab con, mép trái thư đang mở. Kèm nền `--raised` và chữ đậm 600; không thêm màu.

## Typography

**Font:** Public Sans Variable, tự host qua `@fontsource-variable/public-sans` (có bộ tiếng Việt), fallback `system-ui, sans-serif`.
**Mono:** `ui-monospace, "Cascadia Mono", Consolas` cho phím tắt (`kbd`) và khối chẩn đoán.

**Character:** Grotesk trung tính, đọc rõ ở 13px, dấu tiếng Việt không vỡ.

### Hierarchy
- **Title** (600, 26/32px, -0.015em): một `h1` mỗi màn.
- **Section** (600, 16/24px): `h2`, tiêu đề thẻ, tiêu đề thư đang mở.
- **Body** (400, 13/20px): mặc định toàn app; tên luật, tiêu đề trống dùng 14px 600.
- **Label** (500, 12/16px, chữ thường): nhãn nhóm bộ lọc, đầu cột bảng, meta, hint, tag, pill.

### Named Rules
**The Tabular Rule.** `body` bật `font-variant-numeric: tabular-nums`; cột số căn phải (`.num`).

**The Weight Ladder Rule.** Phân cấp bằng độ đậm 400/500/600 và màu text/muted, không bằng cỡ chữ lớn hay chữ in hoa.

## Layout

- **Khung:** lưới `56px | 1fr`. Thanh icon dính trên cùng, cao 100vh; trang `max-width: 1440px`, padding `24px 32px 48px`.
- **Đầu màn:** `h1` + một dòng meta 12px muted, cách nội dung 16px. Khi có nút chính ở đầu màn (Tổng quan, Luật): `head-row` flex, căn đáy, hai đầu, gap 16px. Tab con (nếu có) cách 12px, gap 24px, cao 36px.
- **Bề rộng khối đơn:** `panel-narrow` 720px (thẻ Tự gắn nhãn), `panel-wide` 1040px.
- **Duyệt (3 cột trong một thẻ):** `232px | 1fr | minmax(360px, 420px)`. Cột lọc và cột phải (`mail-side`) dính khi cuộn, cao tối đa 100vh. Cột giữa có thanh công cụ dính 44px (Chọn tất cả, đếm thư) rồi danh sách thư 2 dòng (người gửi + giờ / tiêu đề + tag nhóm). Cột phải là thư đang chọn, chọn nhiều thì thành thao tác hàng loạt.
- **Nhật ký (2 cột):** cùng khung, lớp `is-two-col`: lọc 232px | thanh công cụ 44px + bảng lượt, dòng mở ra chi tiết.
- **Luật (2 cột):** `1fr | minmax(400px, 0.75fr)`: danh sách luật | trình sửa, Chạy thử, Dịch vụ. Trong trình sửa, các cặp ô dùng `form-grid` `1.4fr | 1fr`, gap 16px.
- **Tổng quan:** Việc cần làm → bảng tài khoản → chân 2 cột `1.2fr | 1fr` (AI, Máy này).
- **Sắp xếp lại:** form lượt mới một hàng (`inline-form`) → bảng lượt.
- **Nhịp:** `--gap` 16px giữa khối, `--pad` 20px lề trong thẻ; dòng bảng 44px, đầu bảng 32px, dòng bộ lọc 30px, việc cần làm 44px.
- Không có breakpoint: chỉ desktop 1280–1920.

## Elevation & Depth

Phẳng, tách lớp bằng tông nền và viền 1px. Bóng chỉ có hai mức và gần như không thấy ở theme sáng.

- **Card** (`--shadow`): sáng `0 1px 2px rgb(22 22 24 / 6%)`; tối `0 12px 28px rgb(0 0 0 / 20%)`.
- **Overlay** (`--overlay-shadow`): menu theme, hộp xác nhận, toast. Sáng `0 12px 32px rgb(22 22 24 / 16%)`; tối `0 12px 28px rgb(0 0 0 / 45%)`.
- Backdrop hộp thoại: `rgb(10 10 12 / 45%)`.

**The Flat Surface Rule.** Không gradient, không glow, không bóng màu. Theme tương phản cao bỏ bóng, overlay thành viền 2px đen.

## Shapes

Bo nhỏ cho khối, tròn hẳn cho nút. Thẻ, ô nhập, select, khối trích dẫn, nút nhóm (`.cat`): 6px. Bộ lọc, tooltip, `kbd`, mục theme, chip nhãn: 4px. Mục thanh icon: 8px. Tag và pill: 11px (dạng viên). Nút, link `.open` và chấm tài khoản: tròn. Icon SVG 16px (18px ở thanh icon), nét 1.75, đầu tròn.

## Components

### Buttons
- **Mặc định:** cao 32px, padding 0 14px, viền `--line-strong`, nền surface, 500. Hover: viền `--control`, nền raised.
- **Primary:** nền và viền ink, chữ on-ink, 600; hover trộn 84% ink với surface; disabled opacity 0.55.
- **Danger:** nền neg-bg, chữ neg-ink, viền neg-edge.
- **Text:** không viền, gạch chân 1px, offset 3px, 600 (Hoàn tác, Chi tiết, Huỷ trong bảng).
- **Remove:** trong suốt, chữ muted; hover viền `--control`, chữ text. Không đỏ: đỏ dành cho "Cần kết nối lại".
- **Lỗi ngắn cạnh nút** (`.inline-error`): chữ text, cỡ small, đậm 600, kèm icon alert. Không đỏ.
- **Open (link Mở trong Gmail):** hình nút mặc định + icon mũi tên lệch 2px khi hover.

### Chấm tài khoản, chip nhãn, tag, pill
- **Chấm tài khoản:** tròn 10px, không co, luôn có email/tên đứng cạnh (bộ lọc, bảng, thư đang mở).
- **Chip nhãn** (`label-chip`): tên nhóm/nhãn Gmail sẽ được gắn hoặc đã gắn (luật, Chạy thử, AI gợi ý, Dọn nhóm, Nhật ký, Sắp xếp lại). Viền `--border`, nền raised, chữ text 12px 600, bo 4px, xuống dòng được.
- **Tag:** nền raised, chữ muted 12px 500, dạng viên; nhóm thư trong danh sách, độ chắc AI, "Luật dừng".
- **Pill trạng thái:** nền surface, viền và chữ neg/warn, icon 13px nét 2.2, chữ 12px 600.

### Inputs
- Viền 1px `--control`, nền surface, bo 6px, cao tối thiểu 32px, padding 6px 10px. Focus: viền ink, outline 2px ink.
- Checkbox/radio 16px, `accent-color: ink`. Công tắc 34×20px: tắt nền line-strong, bật nền ink.

### Navigation (thanh icon)
- Mục 40×40px, chữ muted; hover và trang hiện tại: nền raised, chữ text, trang hiện tại có vạch ink 1px ở mép phải (`right: -8px`, cách trên dưới 8px).
- Tooltip ink 12px 500 hiện bên phải sau 120ms; badge số thư chờ duyệt (ink, tối đa "999+").
- Chân thanh: icon lỗi tải (bấm để thử lại) và nút Giao diện mở popover 232px liệt kê 6 theme, mỗi theme có ô xem trước "Aa" vẽ bằng token của chính nó.

### Bộ lọc và danh sách thư
- Bộ lọc cao 30px, chữ muted; đang chọn: nền raised, chữ text 600, `inset 1px 0 0 ink`. Số đếm căn phải, muted.
- Thanh công cụ cột giữa: dính trên cùng, cao 44px, padding `0 16px 0 14px`, kẻ dưới `--border`, nền surface.
- Thư: lưới `30px | 1fr` (ô chọn | nội dung), kẻ dưới `--rule`; đang mở = nền raised + vạch ink 1px mép trái; được tick = 7% ink trộn surface.
- Thư đang mở: tiêu đề 16px, khối trích dẫn nền raised; nút "Đúng" là primary rộng hết cột kèm `kbd` Enter; 11 nhóm là lưới 2 cột gap 6px (`cat-grid`), mỗi nút bo 6px có `kbd` 1–0, nhóm AI gợi ý viền ink.

### Bảng dữ liệu (`.data`)
Dòng 44px, đầu cột 32px label muted, kẻ `--rule`, hover raised. Dòng mở được: dòng đang mở nền raised, ngay dưới là `detail-row` (ẩn bằng `hidden` khi đóng) nền raised, không kẻ trên, padding `4px 20px 14px 42px`, danh sách bên trong tối đa 640px. Cột số căn phải, cột thao tác co sát phải. Cột tài khoản: chấm màu + email 600.

### Việc cần làm (`.todo-list`)
Danh sách trong khung viền, mỗi mục 44px: icon + chữ + nút. Mục đỏ/hổ phách tô cả dòng bằng `neg-bg`/`warn-bg` và chữ tương ứng; không có việc gì thì một dòng muted có icon.

### Thông báo
- `notice`: khung viền `--border`, bo 6px, padding 10px 14px. `notice.error`: nền raised, icon 18px. `notice.hold`: trung tính (mục Trạng thái).
- Dòng kết quả trong thẻ (`card-status`, phần tử `output`): chữ text 550, lề `--pad`; Chạy thử chuyển nó về `sr-only` khi đã xong.
- Email dài (tài khoản Claude ở thẻ AI) cắt bằng dấu ba chấm, không xuống dòng.

### Toast có Hoàn tác
Góc phải dưới (24px), nền ink, chữ on-ink, bo 6px, overlay shadow; nút chữ "Hoàn tác" và nút đóng 28px. Vào bằng `enter` 180ms.

### Hộp xác nhận
`<dialog>` rộng tối đa 440px, padding 20px, tiêu đề `h2`, thân 14/21px muted, nút Huỷ + primary căn phải. Mọi thao tác ghi Gmail hàng loạt (xếp nhiều thư, Tự gắn nhãn, Dọn nhóm, Hoàn tác lượt) và xoá/bỏ thay đổi luật đi qua `ask()`; tiêu đề nêu số thư.

### Motion
Chuyển màu 120–150ms, `--ease: cubic-bezier(0.2, 0.7, 0.2, 1)`; `enter` 180ms (dịch 6px, mờ 0.6 → 1) cho dialog và toast. `prefers-reduced-motion: reduce` tắt mọi animation và transition.

## Do's and Don'ts

### Do:
- **Do** dùng token (`var(--…)`) cho mọi màu, bo, khoảng cách; theme mới phải khai đủ bộ token trên `[data-theme]` như paper/navy/contrast.
- **Do** đặt tên tài khoản ngay cạnh chấm màu, gán slot qua `accountSlots()`.
- **Do** vẽ trạng thái bằng icon + chữ; ổn = icon check + chữ muted; tạm dừng = khung trung tính + icon pause.
- **Do** đánh dấu chọn bằng vạch ink 1px + nền raised.
- **Do** hiện tên nhãn sẽ gắn bằng chip nhãn trước khi ghi.
- **Do** hỏi xác nhận kèm số thư trước mọi thao tác ghi Gmail hàng loạt, và cho Hoàn tác sau đó.
- **Do** giữ tương phản chữ ≥ 4,5:1 ở cả 6 theme; focus luôn thấy (outline 2px ink, 3px ở tương phản cao).
- **Do** viết chữ giao diện tiếng Việt có dấu.

### Don't:
- **Don't** tải gì từ ngoài: CSP `default-src 'self'` (không CDN, không font ngoài, không thư viện UI).
- **Don't** dùng emoji hay ký tự làm icon; icon là SVG nội tuyến trong `Icon`.
- **Don't** dùng đỏ hay hổ phách cho việc khác, và không dùng xanh lá cho "ổn".
- **Don't** thêm màu nhấn thương hiệu, gradient, glow, chấm nhấp nháy.
- **Don't** dùng màu tài khoản để tô nền, chữ hay viền lớn.
- **Don't** làm bố cục cho điện thoại; khổ hỗ trợ là 1280–1920.
- **Don't** dùng select ghi thẳng khi đổi giá trị cho thao tác Gmail.
