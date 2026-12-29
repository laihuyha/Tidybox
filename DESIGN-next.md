# Thiết kế giao diện mới của Tidybox

Hướng "Bảng cột", Sir chọn và duyệt thiết kế ngày 2026-12-28. Áp dụng cho `ClientApp/src/next/`; giao diện cũ vẫn theo `DESIGN.md`.
Token và thành phần: `src/next/next.css`. Các trục và giá trị chọn được: `src/next/look.ts`. Chuyển động: `src/next/motion.ts`.

## Khuôn chung
- Thanh bên 208 px: 5 màn, dưới là lọc theo tài khoản (chỉ hiện ở danh sách có lọc: Duyệt, Luật, Nhật ký, Sắp xếp lại), cuối là nút Giao diện.
- Duyệt, Luật, Nhật ký: danh sách ở giữa, khung chi tiết bên phải 340 px (400 px từ 1700 px trở lên; 420 px khi sửa luật).
- Sắp xếp lại: ô tạo lượt ở trên, dưới là 3 cột Đang quét, Chờ Áp dụng, Đã xong.
- Tổng quan: 2 cột, từ 1700 px là 3 cột. Việc cần làm luôn ở đầu.

## Đổi chỗ so với giao diện cũ
| Chức năng | Chỗ mới |
|---|---|
| Lọc theo nhóm ở Duyệt | Chính là các cột |
| Duyệt cả nhóm | Nút "Đúng cả N thư" ở đầu cột, có hỏi lại |
| Chạy thử, Sửa, Xoá luật | Khung phải, sau khi chọn luật |
| Dịch vụ | Thẻ riêng trong màn Luật |
| Chi tiết lượt ở Nhật ký | Khung phải |
| Phím mới | ← → chuyển cột, b bỏ qua, z hoàn tác lần gắn nhãn vừa rồi; các phím cũ giữ nguyên |

## Token
Mỗi trục là một thuộc tính trên thẻ html: `data-layout`, `data-palette`, `data-mode`, `data-density`, `data-text`, `data-radius`, `data-motion`. Thành phần chỉ đọc biến CSS. Giá trị nằm ở đầu `next.css`. Thêm bảng màu là thêm một khối `[data-palette=...]`.

Bảng màu chọn trong menu Giao diện: Hoàng hôn (mặc định), Biển, Rừng, Thông, Than. Mỗi bảng có bộ sáng và bộ tối riêng. Nền xếp ba bậc: trang (`--bg`), cột (`--col`), thẻ (`--panel`). `--acc` chỉ cho nút chính, liên kết, công tắc và thư hiện tại; `--navon` cho mục đang mở ở thanh bên; cột biểu đồ dùng `--bar`. Đỏ, hổ phách và màu tài khoản giống nhau ở mọi bảng.

Font Archivo, tự host bằng `@fontsource-variable/archivo` (có tiếng Việt). Cỡ nền 12,5 / 13,5 / 15 px; tiêu đề tính theo em.

## Màu tài khoản
Đo bằng `validate_palette.js --pairs all` của skill dataviz, trên nền khung.
- Sáng: #0b5bae #10a49e #406113 #941862 #ab6aea. Đạt hết.
- Tối: #3f80d0 #36bdb4 #5c8a18 #d4409a #b98af8. Tách màu đạt, tương phản từ 3:1 trên thẻ tối của Biển và Hoàng hôn. Hai màu sáng hơn dải khuyên dùng một chút (0,726 và 0,723 so với 0,70).
- Cặp gần nhau nhất với người khó phân biệt xanh lam và vàng ở mức 7,4 đến 7,6 (dưới 8), nên chấm màu luôn đi cùng tên tài khoản.

## Màu trạng thái
Đỏ chỉ cho "cần kết nối lại", hổ phách chỉ cho "chưa đồng bộ được" và "hở". Lỗi khác dùng màu chữ thường kèm biểu tượng.

## Chuyển động
- Chuyển động do sự kiện gọi, không gắn vào lúc vẽ. Nhờ vậy lượt tự làm mới 15 giây không chạy lại gì.
- Thời lượng 120 / 180 / 240 ms, easing `cubic-bezier(.2,.7,.2,1)`, chỉ đổi transform và opacity.
- Đổi màn và đổi sáng tối dùng View Transitions; danh sách so vị trí trước và sau rồi trượt; phím luôn được xử lý ngay.
- Mức Nhẹ bỏ hết di chuyển, chỉ mờ dần. `prefers-reduced-motion` thì tắt hẳn.

## Cần nhớ khi sửa
- API Duyệt trả tối đa 500 thư mỗi lần. "Đúng cả N thư" chỉ tính thư đã nạp và ghi đúng con số đó.
- Hoàn tác trả nhãn cũ cho thư nhưng thư không quay lại hàng chờ duyệt (backend làm vậy ở cả hai giao diện).
- Lượt quét không có ước lượng tổng nên không vẽ thanh phần trăm.
- Đang sửa luật mà đổi màn, đổi thẻ, chọn luật khác hoặc tắt giao diện mới thì hỏi trước.
- Giao diện mới dùng lại thẻ AI, Dọn nhóm và Chạy thử của giao diện cũ. Đổi tên class trong `ai.tsx`, `consistency.tsx`, `preview.tsx` thì sửa cả `next.css`.
