# Hướng dẫn sử dụng Tidybox

Cài đặt và cấu hình: xem [README](../README.md). Tài liệu này nói cách dùng hằng ngày, theo từng màn.

## Tidybox làm gì với thư của bạn

- Chỉ thêm, gỡ nhãn `Hub/...`, đánh dấu đã đọc hoặc quan trọng khi luật yêu cầu. **Không xoá thư**, không lưu trữ (archive), không gửi thư.
- Mọi lần ghi lớn vào Gmail (gắn nhãn hàng loạt, áp luật sau Chạy thử, áp một lượt Sắp xếp lại, xếp một người gửi, xoá nhãn trống) đều hỏi lại kèm số thư.
- Thao tác của luật và AI được ghi ở **Nhật ký** và hoàn tác được trong 7 ngày.
- Dữ liệu nằm trên máy bạn. AI chạy qua gói Claude cá nhân (hoặc AI khác bạn bật), chỉ nhận người gửi, tiêu đề và đoạn trích ngắn của thư.

### Nhóm và nhãn

Mỗi thư được xếp vào một trong 11 nhóm, thành nhãn `Hub/<Nhóm>`:

Quan trọng · Công việc · Hoá đơn · Thuê bao · Đơn hàng · Bản tin · Quảng cáo · Rác · Bảo mật · Mạng xã hội · Khác

Thư từ một dịch vụ đã khai (màn Luật, khung Dịch vụ) vào nhãn con: thư `shopee.vn` vào `Hub/<Nhóm>/Shopee`, ngân hàng vào `Hub/<Nhóm>/Ngân hàng/<Tên>`.

Thư đi qua theo thứ tự: **luật** của bạn trước; thư không khớp luật nào thì gửi **AI** (khi bật). AI chắc chắn thì gắn nhãn (khi bật Tự gắn nhãn), không chắc thì chờ bạn ở màn **Duyệt**.

## Khung chung

- **Thanh icon bên trái**: Tổng quan, Duyệt, Luật, Nhật ký, Sắp xếp lại. Rê chuột lên icon để thấy tên. Icon Duyệt có số thư đang chờ.
- **Giao diện** (icon nửa tròn ở chân thanh): Theo hệ thống, Sáng, Giấy ấm, Tối, Xanh đêm, Tương phản cao. Lựa chọn được nhớ trên trình duyệt.
- **Màu tài khoản**: mỗi tài khoản có một chấm màu cố định (xếp theo thứ tự kết nối, nên nối thêm tài khoản không đổi màu các tài khoản cũ), giống nhau ở mọi màn. Tên tài khoản luôn hiện cạnh chấm.
- **Màu trạng thái**: đỏ chỉ dùng cho "cần kết nối lại"; hổ phách cho "chưa đồng bộ được" và "hở" (có khoảng thời gian chưa đồng bộ). Trạng thái nào cũng có chữ đi kèm.
- Không tải được danh sách tài khoản thì chân thanh hiện icon cảnh báo; bấm để thử lại.

## Tổng quan

Màn mở đầu, trả lời câu "hôm nay có gì cần làm".

**Việc cần làm** (chỉ hiện khi có):

| Dòng | Bấm gì |
|---|---|
| Tài khoản cần kết nối lại | **Kết nối lại**, đăng nhập Google lại |
| Chưa đồng bộ được | Chờ vòng sau; kéo dài thì xem Chẩn đoán |
| Hở (khoảng thư chưa đồng bộ, thường do tắt app lâu) | **Sắp xếp lại khoảng này** |
| Chưa nạp thư trước dd/mm (thư có trước lúc kết nối chưa vào Tidybox) | **Nạp thư cũ**: tạo lượt quét toàn bộ hộp thư, chỉ đọc Gmail |
| Đang nạp thư cũ | **Xem tiến độ**; quét xong bấm Áp dụng ở Sắp xếp lại |
| Luật đang dừng ở tài khoản | **Bật lại luật** (luật tự dừng khi xếp hơn 200 thư trong 1 giờ ở một tài khoản). Hỏi lại kèm số thư đã lưu trong lúc dừng mà luật sẽ xét |
| N thư chờ duyệt | Mở màn Duyệt |
| N lượt chờ Áp dụng | Mở màn Sắp xếp lại |

**Bảng tài khoản**: đồng bộ lần cuối, số thư chưa đọc, số thư chờ duyệt, công tắc AI từng tài khoản, nút **Mở Gmail**. Dòng **Cộng** ở cuối.

**AI phân loại**: công tắc bật/tắt AI, tài khoản Claude đang dùng và nút **Đăng nhập Claude**, số lần gọi hôm nay so với hạn mức, số thư đang chờ gửi, số thư đã gắn nhãn.

**Thứ tự ưu tiên** (trong khung AI phân loại): bật tắt và đổi thứ tự Claude, ChatGPT, Gemini, Grok. Mỗi lúc một AI xử lý thư, AI lỗi thì thư chuyển sang AI kế tiếp đang bật. AI chưa có trên máy thì bấm **Cài đặt**, đồng ý, rồi bấm **Đăng nhập** bằng tài khoản có gói của bạn; không cài thì AI đó được bỏ qua. **Ý kiến thứ hai** ở màn Duyệt chỉ chạy khi Claude là AI đang dùng.

- **Gửi AI các thư cũ**: đưa thư đã lưu mà AI chưa xếp vào hàng chờ.
- **Gắn nhãn N thư chắc chắn**: gắn nhãn cho các thư AI chắc chắn mà chưa gắn. Hỏi lại trước khi ghi; giữ trang mở tới khi xong.
- Bảng kết quả theo 11 nhóm nằm trong mục gập.

**Máy này** và **Chẩn đoán**: thông tin cài đặt và các nút gọi thử (xem README, mục Kiểm sau khi cài).

**Kết nối tài khoản**: nút ở góc trên, thêm một Gmail mới.

## Duyệt

Nơi bạn xác nhận những thư AI chưa chắc. Có 3 tab: **Thư chờ duyệt**, **Dọn nhóm**, **Tự gắn nhãn**.

### Thư chờ duyệt

Bố cục 3 cột như một trình mail:

1. **Bộ lọc**: theo tài khoản (chấm màu + số thư) và theo nhóm AI gợi ý.
2. **Danh sách thư**: người gửi, tiêu đề, gợi ý của AI.
3. **Thư đang chọn**: đoạn trích, nhóm AI gợi ý kèm độ chắc và lý do, nút **Đúng**, 11 nhóm để chọn nhóm khác, **Bỏ qua**, **Mở trong Gmail**.

Phím tắt (chỉ chạy khi con trỏ đang ở trong màn Duyệt, ví dụ ở danh sách thư; mở màn là con trỏ tự vào thư đầu):

| Phím | Việc |
|---|---|
| `j` / `k` | Thư sau / thư trước |
| `Enter` | Đúng, xếp vào nhóm AI gợi ý |
| `1`–`9`, `0` | Xếp vào nhóm có số đó (nhóm thứ 11 bấm chuột) |
| `x` | Chọn hoặc bỏ chọn thư để làm hàng loạt |
| `Esc` | Bỏ chọn tất cả |

- Xếp xong một thư, màn tự chuyển sang thư kế.
- Sau mỗi lần xếp có thông báo nổi kèm **Hoàn tác** (gỡ nhãn vừa gắn, hỏi lại kèm số thư).
- Chọn nhiều thư (`x`) thì cột phải thành thao tác hàng loạt: **Đúng cả N thư theo AI**, chọn một nhóm cho cả nhóm thư, hoặc **Bỏ qua N thư**. Làm hàng loạt luôn hỏi lại kèm số thư.
- **Bỏ qua**: thư giữ nguyên trong Gmail, không gắn nhãn, rời khỏi danh sách chờ.

### Dọn nhóm

- **Thư cùng loại, cùng nhóm**: "cùng loại" là cùng người gửi và cùng tiêu đề khi bỏ các con số ("Sao kê tháng 11" và "Sao kê tháng 12" là một loại). Khi một loại đã có ít nhất 3 thư được xếp và 80% nằm ở một nhóm, các thư AI xếp lệch nhóm hiện ở đây. Có nút chuyển chúng về nhóm chung, và nút đổi các gợi ý đang chờ duyệt theo nhóm đó.
- **Đếm nhãn trống** / **Xoá N nhãn trống**: dọn các nhãn `Hub/...` không còn thư. Nhãn `Hub/!Claude-Login` không bao giờ bị xoá.
- **Người gửi ở nhiều nhóm**: chọn một nhóm cho cả người gửi thì Tidybox tạo một luật cho người gửi đó (đặt cuối danh sách luật) và áp cho thư đã có của họ; thư bạn tự xếp và thư luật khác đã xếp giữ nguyên. Bấm **Giữ tách** khi người đó thật sự gửi nhiều loại thư (ví dụ biên nhận và quảng cáo). Thư do luật xếp không tính ở đây.

### Tự gắn nhãn

- Công tắc **Tự gắn nhãn**: bật thì thư AI chắc từ 80% trở lên được gắn nhãn ngay ở vòng đồng bộ, thư không chắc vào Thư chờ duyệt. Tắt thì mọi kết quả AI chờ bạn duyệt.
- **AI đúng**: tỉ lệ thư AI gợi ý đúng trong số thư bạn đã duyệt. Dùng số này để quyết định có bật tự gắn nhãn hay không.
- **Ý kiến thứ hai**: gửi các thư đang chờ duyệt cho model mạnh hơn (Sonnet) xét lại. Thẻ ghi số thư, số lần gọi tối đa và số lần gọi còn trong ngày; không tính tài khoản tắt AI, thư đã vào Thùng rác hoặc Spam thì rời danh sách. Bấm **Chấm lại N thư** thì hỏi lại kèm số thư. Trong lúc chấm, các thư này tạm rời danh sách; thư được chấm chắc chắn có nhãn ở vòng đồng bộ kế tiếp (khi bật Tự gắn nhãn), còn lại quay về kèm gợi ý mới. Chấm dừng giữa chừng nếu bạn tắt AI, AI tạm dừng hoặc hết lượt gọi trong ngày.

## Luật

Luật xếp thư mới mà không cần AI, chạy theo thứ tự từ trên xuống; **luật đầu tiên khớp được áp**.

Màn chia 2 cột: bên trái là **Đề xuất luật** (khi có) và danh sách luật theo thứ tự xét; bên phải là khung sửa luật, khung Chạy thử (khi đang mở) và **Dịch vụ**.

- **Thêm luật**: tên, nhóm đích, rồi điều kiện:
  - Domain người gửi, địa chỉ người gửi, tiêu đề có chữ, tiêu đề khớp biểu thức (regex), List-Id, thư có nút huỷ đăng ký.
  - Chọn **Khớp mọi điều kiện đã điền** hoặc **Khớp một điều kiện bất kỳ**.
  - **Làm thêm**: đánh dấu đã đọc, đánh dấu quan trọng, không gửi thư khớp luật cho AI.
  - **Tài khoản**: mọi tài khoản hoặc chọn từng tài khoản.
- Mỗi luật có **Chạy thử** (xem luật sẽ xếp bao nhiêu thư đã lưu, rồi bấm Áp dụng nếu đúng), **Sửa**, **Xoá**, mũi tên đổi thứ tự, công tắc bật/tắt.
- **Đề xuất luật**: hiện khi bạn đã tự xếp ít nhất 3 thư cùng domain vào một nhóm. Bấm **Tạo luật** để mở sẵn luật đó.
- **Dịch vụ**: bảng domain → tên dịch vụ, quyết định tên nhãn con. Tick **Ngân hàng** để vào nhánh `Ngân hàng/<Tên>`.
- Luật tự dừng ở một tài khoản khi xếp hơn 200 thư trong 1 giờ (chặn luật viết sai). Thư mới vẫn được lưu; bấm **Bật lại** sau khi kiểm.

## Nhật ký

Các thao tác Tidybox đã ghi vào Gmail trong 7 ngày qua (tối đa 500 thao tác gần nhất), **gom theo lượt**: cùng tài khoản, cùng loại, cùng phút thành một dòng, ví dụ "AI gắn nhãn 49 thư" kèm "6 nhãn".

- Cột trái lọc theo **tài khoản** và **loại**: Luật (xếp thư mới, áp cho thư đã có), AI, Bạn xếp (duyệt gợi ý, thư cùng loại, nhãn dịch vụ, bỏ nhãn cũ khi bạn tự chuyển nhóm trong Gmail), Hoàn tác. Số bên cạnh là số lượt.
- **Chi tiết** mở danh sách nhãn của lượt: mỗi nhãn bao nhiêu thư, có đánh dấu đã đọc hay quan trọng không.
- **Hoàn tác** trên một dòng hoàn tác cả lượt (hỏi lại kèm tổng số thư); trong Chi tiết hoàn tác được từng nhãn. Có ở thao tác của luật và AI, trong 7 ngày. Hoàn tác không đưa thư trở lại danh sách chờ duyệt.

## Sắp xếp lại

Dùng cho thư cũ: thư có trước lúc kết nối tài khoản, hoặc khoảng hở khi app tắt lâu.

1. **Lượt mới** (một hàng trên cùng): chọn tài khoản, **Từ ngày**, **Đến hết ngày**, hoặc tick **Toàn bộ hộp thư**, rồi **Bắt đầu quét**.
2. Lượt quét chạy nền, chưa đổi gì trong Gmail. Bảng các lượt hiện: tài khoản, khoảng thư, trạng thái, số thư đã xét, số thư nạp thêm (thư chưa có trong Tidybox), số thư luật sẽ xếp.
3. Quét xong, lượt chuyển sang **chờ Áp dụng** và tự mở chi tiết: số thư theo từng luật, và ô **Gửi AI N thư không khớp luật** (tick sẵn, ghi số lần gọi tối đa). Bấm **Áp dụng** (hỏi lại kèm số thư) để luật gắn nhãn; nếu để tick, thư không khớp luật vào hàng chờ AI (AI chắc thì tự có nhãn, còn lại vào màn Duyệt).
4. Thư đã đổi từ lúc quét bị bỏ qua khi áp. Đang quét thì bấm **Huỷ** được.

Lượt áp xong ghi vào Nhật ký, hoàn tác được trong 7 ngày.

## Thư đăng nhập Claude

Thư "Your secure link to Claude is here" gửi từ domain đúng (Gmail xác thực DMARC) được gắn nhãn `Hub/!Claude-Login` để tool Fleet xử lý. Tidybox không lưu đoạn trích của thư này, không mở link, luật không đụng tới; thư giả cùng tiêu đề bị gỡ nhãn. Chi tiết cài đặt ở README.

## Khi có sự cố

| Thấy gì | Làm gì |
|---|---|
| Tài khoản báo cần kết nối lại | Bấm **Kết nối lại** ở Tổng quan. App Google còn ở chế độ Testing thì việc này lặp lại mỗi 7 ngày (xem README) |
| AI không chạy, khung AI báo tạm dừng | Xem dòng lý do trong khung. Hết phiên Claude thì bấm **Đăng nhập lại**; AI tự chạy tiếp sau khi đăng nhập |
| Trang không mở được | App chưa chạy hoặc đang khởi động lại (vài giây sau mỗi lần build khi dùng `dotnet watch`) |
| Luật đang dừng | Kiểm luật vừa thêm ở màn Luật bằng **Chạy thử**, rồi **Bật lại** |
| Muốn biết app đã làm gì, lỗi ở đâu | Đọc log JSON ở `%LOCALAPPDATA%\Tidybox\logs\` (mỗi ngày một file, chỉ có id và con số). Lượt đồng bộ không có thư mới gộp 1 dòng mỗi giờ; muốn xem từng thư thì đặt `Tidybox:FileLog:MinimumLevel` thành `Debug` rồi chạy lại app |
| Dòng "chưa đồng bộ được" hiện thoáng qua rồi hết | Gmail trả lỗi tạm thời; app tự thử lại vòng sau. Lỗi khi đếm thư chưa đọc không làm hỏng lượt đồng bộ, chỉ giữ số cũ |
