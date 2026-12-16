# Product

<!-- impeccable:product-schema 1 -->

## Platform

web (chỉ desktop, khổ 1280–1920; không dùng trên điện thoại)

## Users

Một người dùng duy nhất là chủ máy, quản lý nhiều tài khoản Gmail của mình (cá nhân và công việc). Có ngày để tab Tidybox mở cả ngày và liếc trạng thái khi cần; có ngày chỉ mở vài lần để xử lý một đợt. Việc chính: biết thư đến đã được xếp đúng nhóm chưa, xử lý phần chưa chắc, chỉnh luật khi thấy xếp sai.

## Product Purpose

Một tool dễ nhìn, dễ quản lý, giúp quản lý tốt thư đến ở mọi hộp thư và phân loại tốt. Thư được gắn nhãn `Hub/<Nhóm>/<dịch vụ>` ngay trong Gmail, bằng luật của người dùng và AI.

## Positioning

Bàn điều khiển cho Gmail, không thay Gmail. Đọc thư vẫn ở Gmail; Tidybox xếp, cho duyệt, cho chỉnh luật, và giữ nhật ký mọi thay đổi. Nhãn nằm trong Gmail nên vẫn dùng được khi không mở Tidybox. AI chạy qua claude CLI bằng gói của người dùng, không dùng API key.

## Operating Context

- Chạy local tại 127.0.0.1:5178 trên máy Windows của người dùng; dữ liệu ở SQLite trong máy.
- Chạy trên VM Google Cloud chỉ là tài liệu tham khảo, chưa triển khai (docs/trien-khai-gcp.md): đánh đổi là dữ liệu thư và token rời khỏi máy người dùng.
- Gmail web là nơi đọc thư; Tidybox mở thư bằng link "Mở trong Gmail" đúng tài khoản.
- Đồng bộ theo history của Gmail từ lúc nối tài khoản; thư cũ hơn được nạp qua Sắp xếp lại.

## Capabilities and Constraints

- Màn: Tổng quan, Luật, Duyệt, Nhật ký, Sắp xếp lại.
- Luật theo thứ tự, luật đầu tiên khớp được áp; dịch vụ là tên nhãn con theo domain; có Chạy thử trước khi bật và Đề xuất luật từ thư người dùng tự xếp.
- AI phân loại thư không khớp luật; thư AI chắc từ 80% được tự gắn nhãn khi bật, còn lại vào hàng Duyệt. Có trần lần gọi mỗi ngày. Có tài khoản tắt AI theo chính sách.
- Nhóm: Quảng cáo, Bản tin, Khác, Bảo mật, Quan trọng, Công việc, Thuê bao, Đơn hàng, Hoá đơn, Mạng xã hội, Rác.
- Mọi thao tác ghi Gmail của luật và AI hoàn tác được trong 7 ngày ở Nhật ký. Không bao giờ xoá vĩnh viễn thư. AI chỉ thêm nhãn, không đánh dấu đã đọc, không lưu trữ.
- Thư thanh toán không bao giờ bị AI xếp vào Rác hay Quảng cáo.
- Thư đăng nhập Claude (`Hub/!Claude-Login`): không lưu đoạn trích, luật không đụng, nhãn giữ nguyên.
- Quyền Gmail chỉ `gmail.modify`; token mã hoá, không ghi log; không log tiêu đề, người gửi, đoạn trích.
- Kỹ thuật: .NET 10 Minimal API + EF Core SQLite; React 19 + Vite, CSS thuần, không thư viện UI. CSP `default-src 'self'`: không CDN, không font ngoài.
- Chữ giao diện tiếng Việt có dấu; không emoji.

## Brand Commitments

- Tên: Tidybox.
- Màu trạng thái dành riêng: đỏ chỉ cho "cần kết nối lại"; hổ phách chỉ cho "chưa đồng bộ được" và "hở". Trạng thái luôn có icon và chữ.
- Người dùng không thích bố cục hiện tại (12/2026): bản thiết kế lại không giữ bố cục cũ.

## Evidence on Hand

Dữ liệu thật chỉ có trên máy người dùng. Ảnh chụp có thư thật chỉ để trong `.taste-skill/` (gitignored), không đăng ra ngoài; minh hoạ dùng dữ liệu giả. Không có khách hàng, đánh giá hay số liệu công khai nào: không bịa.

## Product Principles

1. Gmail là nơi giữ sự thật: Tidybox chỉ thêm nhãn, mọi thứ vẫn đúng khi tắt Tidybox.
2. Không đổi gì trong Gmail mà người dùng không thấy trước số thư và không hoàn tác được.
3. Việc cần người dùng xử lý đứng trước; thống kê và cài đặt đứng sau.
4. Nội dung thư ở lại trong máy; không đưa vào log hay ra ngoài.
5. Dễ nhìn hơn là đầy đủ: điều gì không giúp quản lý thư thì không chiếm chỗ.

## Accessibility & Inclusion

Tương phản chữ ≥ 4,5:1 ở cả theme sáng và tối; dùng được hoàn toàn bằng bàn phím, có focus nhìn thấy; tôn trọng `prefers-reduced-motion`.
