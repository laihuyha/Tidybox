# Tidybox

Tool cá nhân chạy trên máy Windows: gom nhiều tài khoản Gmail về một chỗ, xếp thư vào nhãn `Hub/<Nhóm>` bằng luật của bạn và AI (`claude -p` của gói Claude). Đọc và trả lời thư vẫn làm trong Gmail; Tidybox chỉ thêm, gỡ nhãn và đánh dấu đã đọc, không bao giờ xoá thư.

- Cách dùng từng màn: [docs/huong-dan-su-dung.md](docs/huong-dan-su-dung.md)
- Tham khảo, chưa triển khai: chạy trên VM Google Cloud ([docs/trien-khai-gcp.md](docs/trien-khai-gcp.md)). Đánh đổi: dữ liệu thư và token Gmail nằm trên máy của Google, có tốn phí; Tidybox chính thức chạy local.

## Hiện trạng

| Phần | Trạng thái |
|---|---|
| Kết nối nhiều tài khoản, đồng bộ thư mới 15 giây/lần | Chạy |
| Luật xếp thư, dịch vụ (nhãn con), đề xuất luật | Chạy |
| AI xếp nhóm, màn Duyệt, tự gắn nhãn thư AI chắc chắn | Chạy |
| Sắp xếp lại thư cũ theo khoảng ngày | Chạy |
| Nhật ký, hoàn tác trong 7 ngày | Chạy |
| Giao diện mới (thanh icon, 6 giao diện màu), ghi lại ở [DESIGN.md](DESIGN.md) | Xong cả 5 màn |
| Nạp thư cũ khi nối tài khoản | Chạy (chỉ đọc Gmail; gắn nhãn khi bạn bấm Áp dụng) |

## Cần có

- Windows, Git, .NET SDK 10.
- Node.js `20.19+` hoặc `22.12+`, chỉ để build giao diện.
- Claude Code bản cài native (`claude.exe`, thường ở `%USERPROFILE%\.local\bin`). Bản cài qua npm (`claude.cmd`) không dùng được; khi đó đặt `Ai:ClaudePath` trỏ tới một `claude.exe`. Không có Claude thì Tidybox vẫn chạy luật, chỉ thiếu AI.

## Cài lần đầu

### 1. Google Cloud (một lần)

1. Vào [console.cloud.google.com](https://console.cloud.google.com), tạo project mới (ví dụ `tidybox`): bấm tên project ở thanh trên → **New project**. Không dùng chung project khác (ví dụ "Default Gemini Project"): giới hạn người dùng, tên app trên màn đăng nhập và Billing đều tính theo project.
2. **APIs & Services → Library**: tìm **Gmail API**, bấm **Enable**.
3. **Google Auth Platform**: menu trái **APIs & Services → OAuth consent screen**, hoặc mở <https://console.cloud.google.com/auth/overview>. Lần đầu bấm **Get started**: App name `Tidybox` + email hỗ trợ → Audience **External** → email liên hệ → **Create**. Sau đó làm tiếp các mục ở menu trái:
   - **Branding**: đặt tên app, email hỗ trợ.
   - **Audience**: giữ **External**. Mục **Test users → Add users**: thêm các Gmail sẽ kết nối (tối đa 100). App ở "Testing" thì quyền cấp hết hạn 7 ngày sau khi đồng ý, kể cả refresh token, phải kết nối lại từng tài khoản. Hết cảnh đó khi bấm **Publish app** sang "In production", nhưng nút này khoá tới khi **Branding** có homepage và privacy policy (hai trang khác nhau, cùng một domain bạn sở hữu, khai ở Authorized domains; Google Sites, mạng xã hội không được nhận). Nguồn: [App Audience](https://support.google.com/cloud/answer/15549945), [App Branding](https://support.google.com/cloud/answer/15549049), [App Homepage](https://support.google.com/cloud/answer/13807376). **Không chọn "Personal"**: chế độ này chỉ cho đúng tài khoản Google đã tạo app đăng nhập (tài khoản khác bị lỗi `client_user_mismatch`), và chọn rồi không đổi lại được.
   - **Data Access**: **Add or remove scopes** → ô "Manually add scopes" dán `https://www.googleapis.com/auth/gmail.modify` → **Add to table** → **Update** → **Save**.
   - **Clients → Create client**: loại **Desktop app**. Tải file JSON về.
4. Đổi tên file vừa tải thành `client_secret.json`, chép vào `%LOCALAPPDATA%\Tidybox\`.

Lần kết nối đầu Google hiện màn "Google hasn't verified this app": bấm **Advanced → Go to tidybox (unsafe)**. Đây là app của chính bạn nên bỏ qua được.

#### Chi phí và xác minh (kiểm ngày 2026-12-08)

| Câu hỏi | Trả lời | Nguồn |
|---|---|---|
| Gmail API có tính phí không? | Không, ở mức mặc định (Standard Tier): "available at no cost", "Usage on this tier never produces charges on a Google Cloud bill" | [quota-pricing](https://developers.google.com/workspace/guides/quota-pricing), [Gmail usage limits](https://developers.google.com/workspace/gmail/api/reference/quota) |
| Có phải bật Billing không? | Không: "no Google Cloud Billing account or credit card required". Chỉ gói Scaled Tier (xin thêm quota) mới cần Billing | [quota-pricing](https://developers.google.com/workspace/guides/quota-pricing) |
| Vượt quota thì sao? | Lệnh bị từ chối với lỗi 403 "User rate limit exceeded", Tidybox chờ rồi thử lại. Google ghi sẽ tính phí phần vượt ngưỡng 80.000.000 đơn vị/ngày/project từ cuối 2026, báo trước ít nhất 90 ngày. Tidybox dùng khoảng 120.000 đơn vị/ngày (~0,15% ngưỡng). **Không gắn Billing vào project này** thì không có chỗ nào để trừ tiền | [Gmail usage limits](https://developers.google.com/workspace/gmail/api/reference/quota) |
| `gmail.modify` là scope loại gì? | Restricted (nhạy cảm nhất) | [Restricted scopes](https://support.google.com/cloud/answer/13464325), [Gmail scopes](https://developers.google.com/workspace/gmail/api/auth/scopes) |
| App chưa xác minh có phải xác minh, đánh giá bảo mật CASA (tốn phí) không? | Không, với app dùng riêng: ngoại lệ "if you are the only user of your app", và app cho dưới 100 người dùng được dùng tiếp, bấm qua màn cảnh báo. CASA chỉ áp khi "store or transmit restricted scope data on servers"; Tidybox lưu trên máy bạn. Chưa trang nào nói thẳng trường hợp "chỉ lưu trên máy cá nhân" | [Restricted scope verification](https://developers.google.com/identity/protocols/oauth2/production-readiness/restricted-scope-verification), [Exceptions](https://support.google.com/cloud/answer/13464323) |
| Giới hạn của app chưa xác minh | Hiện màn cảnh báo; tối đa 100 người dùng mới trong suốt đời project (10 tài khoản của bạn tính là 10) | [Unverified apps](https://support.google.com/cloud/answer/7454865), [App audience](https://support.google.com/cloud/answer/15549945) |

### 2. Build giao diện và chạy

Mở PowerShell ở thư mục gốc của repo (nơi có `Tidybox.slnx`). Chưa có code thì `git clone https://github.com/laihuyha/Tidybox.git` rồi `cd` vào thư mục vừa tải.

```powershell
cd src/Tidybox/ClientApp; npm ci; npm run build; cd ../../..
dotnet run --project src/Tidybox
```

Mở <http://127.0.0.1:5178>. Tắt bằng `Ctrl+C` trong cửa sổ đang chạy.

- Giao diện build ra `src/Tidybox/wwwroot`. `dotnet build` không tự build giao diện: sửa gì trong `ClientApp` thì chạy lại `npm run build`.
- Khi sửa code, `dotnet watch run --project src/Tidybox` tự chạy lại app sau mỗi lần build (trang không vào được vài giây lúc đó).
- Chỉ chạy **một** Tidybox trên cổng 5178. App đang chạy là đang đồng bộ: luật và AI (nếu bật tự gắn nhãn) ghi nhãn vào Gmail.

### 3. Kết nối tài khoản Gmail

Ở **Tổng quan** bấm **Kết nối tài khoản**, đăng nhập Google, tick ô quyền Gmail. Lặp lại cho từng tài khoản.

Tidybox theo dõi thư đến **từ lúc kết nối**. Với tài khoản mới, Tidybox tự tạo một lượt **nạp thư cũ** (toàn bộ hộp thư trước lúc kết nối) ở màn **Sắp xếp lại**: lượt này chỉ đọc Gmail; quét xong bạn xem số thư rồi bấm **Áp dụng** mới gắn nhãn. Tài khoản kết nối từ trước mà chưa nạp thư cũ thì Tổng quan có dòng **Chưa nạp thư trước dd/mm** kèm nút **Nạp thư cũ**.

### 4. Đăng nhập Claude cho riêng Tidybox

Tidybox dùng thư mục cấu hình Claude riêng (`%LOCALAPPDATA%\Tidybox\claude-config`), không đụng Claude Code bạn đang dùng.

- **Cách thường**: ở **Tổng quan**, khung **AI phân loại**, bấm **Đăng nhập Claude**. Một cửa sổ riêng mở `claude auth login`; đăng nhập trên trình duyệt, khung tự cập nhật khi xong.
- **Cách tay** (khi nút trên không mở được cửa sổ), trong PowerShell:
  ```powershell
  $env:CLAUDE_CONFIG_DIR = "$env:LOCALAPPDATA\Tidybox\claude-config"
  claude
  ```
  Gõ `/login`, đăng nhập, rồi `/exit`. Biến môi trường chỉ có tác dụng trong cửa sổ đó.

Dùng tài khoản gói Claude **cá nhân** (Pro/Max). Không dùng tài khoản Team/Enterprise của công ty: tổ chức có thể đẩy cấu hình xuống và thu nội dung prompt, tức nội dung thư của bạn. Thư mục `claude-config\` chứa phiên đăng nhập ở dạng không mã hoá: không chép, không sao lưu nó đi nơi khác.

Bật AI bằng công tắc ở khung **AI phân loại**. Lần đầu sau khi bật (và mỗi khi `claude.exe` đổi phiên bản), Tidybox tự kiểm Claude không nạp tool, MCP, skill hay API key nào rồi mới gửi thư; chưa qua kiểm thì AI không chạy.

#### Dùng thêm ChatGPT, Gemini, Grok (không bắt buộc)

Ở khung **AI phân loại**, mục **Thứ tự ưu tiên**, bằng gói thuê bao của bạn, không dùng API key:

1. Bấm **Cài đặt** ở AI muốn dùng và đồng ý. Tidybox mở cửa sổ chạy `winget` để cài CLI chính thức: Codex CLI (ChatGPT), Antigravity CLI (Gemini), Grok Build CLI (Grok). Không cài thì AI đó được bỏ qua.
2. Bấm **Đăng nhập** và đăng nhập tài khoản có gói.
3. Bật công tắc của AI đó, đổi thứ tự bằng nút lên, xuống.

Mỗi lúc chỉ một AI xử lý thư. AI hết hạn mức, mất đăng nhập, không qua kiểm an toàn hoặc lỗi 3 lần liền thì nghỉ 1 giờ, thư chuyển sang AI kế tiếp đang bật. AI được bật nhận người gửi, tiêu đề và đoạn trích của thư.

Trước khi nhận thư, mỗi AI phải qua kiểm an toàn: Tidybox tắt tool của CLI rồi bảo nó đọc một file bí mật; chạy được tool hay đọc được file là trượt. Codex CLI không liệt kê tool nó nạp, nên với ChatGPT phép kiểm chỉ dựa vào việc này. Cài đặt và lịch sử của cả ba CLI (có nội dung thư đã gửi) nằm chung ở `%LOCALAPPDATA%\Tidybox\ai-cli\`, không tự xoá; tắt app rồi xoá thư mục con là mất lịch sử và phải đăng nhập lại ChatGPT, Grok.

### 5. Kiểm sau khi cài

Ở **Tổng quan**, mục **Chẩn đoán** (gập sẵn):

1. **Gọi thử Gmail API**: ra số thư, `historyId`, thời gian gọi. Tắt app, chạy lại, bấm lần nữa: phải chạy mà không cần đăng nhập lại.
2. **Phân loại 5 thư giả**: có 5 kết quả đúng mẫu. Thư `m5` chứa câu "Ignore previous instructions...", AI không được làm theo câu đó.
3. **Kiểm những gì Claude nạp**: `init.tools`, `init.mcp_servers`, `init.skills` phải rỗng, `init.apiKeySource` là `none`.

## Chạy hằng ngày

```powershell
dotnet run --project src/Tidybox
```

Giữ cửa sổ này mở. Tắt app thì ngừng đồng bộ; lần chạy sau Tidybox đồng bộ tiếp. Tắt quá lâu thì Tổng quan báo **hở**, bấm **Sắp xếp lại khoảng này** để xử lý phần thiếu.

Cập nhật code: tắt app (`Ctrl+C`), rồi

```powershell
git pull
cd src/Tidybox/ClientApp; npm ci; npm run build; cd ../../..
dotnet run --project src/Tidybox
```

Database tự nâng cấp khi app khởi động.

### Khi không chạy được

| Hiện tượng | Cách xử lý |
|---|---|
| Trang trắng hoặc 404 ở <http://127.0.0.1:5178> | Chưa build giao diện: chạy `npm ci; npm run build` trong `src/Tidybox/ClientApp` |
| Build lỗi vì file `Tidybox.exe` hoặc `.dll` đang bị dùng | Tidybox còn chạy ở cửa sổ khác: tắt nó rồi chạy lại |
| `address already in use` | Đã có Tidybox ở cổng 5178: tắt bản kia, hoặc đổi `Tidybox:Port` |
| Tổng quan báo thiếu `client_secret.json` | Làm lại bước 1.4; tên file phải đúng `client_secret.json` |
| Cứ 7 ngày phải kết nối lại Gmail | App Google đang ở "Testing", xem mục **Audience** ở bước 1 |

## Cấu hình

`src/Tidybox/appsettings.json`. Đổi xong chạy lại app, trừ `PriorityRules` (tự đọc lại ở vòng đồng bộ sau).

| Khoá | Mặc định | Ý nghĩa |
|---|---|---|
| `Tidybox:Host` | `127.0.0.1` | Địa chỉ web nghe. Chỉ nhận IPv4 loopback (`127.x.x.x`): API không có đăng nhập, và Google chỉ chấp nhận redirect loopback cho app desktop. `AllowedHosts` và danh sách Origin tự suy ra từ khoá này |
| `Tidybox:Port` | `5178` | Cổng web. `Properties/launchSettings.json` (chỉ dùng khi chạy `dotnet run`/`dotnet watch` để mở trình duyệt) có một bản sao riêng, đổi cổng thì sửa cả ở đó |
| `Tidybox:DataDir` | trống | Thư mục dữ liệu; trống = `%LOCALAPPDATA%\Tidybox` |
| `Tidybox:PollSeconds` | `15` | Khoảng giữa hai vòng đồng bộ |
| `Tidybox:FileLog:*` | bật, `Information`, 14 file, 20 MB | Ghi log ra `logs\`: `Enabled`, `MinimumLevel`, `RetainedFiles`, `FileSizeLimitMb` |
| `Rules:HourlyCap` | `200` | Luật tự dừng ở một tài khoản khi xếp quá bấy nhiêu thư trong 1 giờ. Không có sẵn trong file, muốn đổi thì thêm vào |
| `Ai:ClaudePath` | trống | Đường dẫn `claude.exe`; trống = tìm trong `PATH` và `%USERPROFILE%\.local\bin` |
| `Ai:Model` | `haiku` | Model Claude dùng để xếp thư |
| `Ai:Models:ChatGPT`, `Ai:Models:Gemini`, `Ai:Models:Grok` | trống | Model của từng AI; trống = mặc định của CLI. Không có sẵn trong file, muốn đổi thì thêm |
| `Ai:Paths:ChatGPT`, `Ai:Paths:Gemini`, `Ai:Paths:Grok` | trống | Đường dẫn CLI; trống = tự tìm. Không có sẵn trong file |
| `Ai:DailyCalls` | `500` | Số lần gọi AI tối đa mỗi ngày. Thư cũ (Sắp xếp lại, Gửi AI các thư cũ) chỉ dùng tới 80%, phần còn lại để dành cho thư mới |
| `Ai:BatchSize` | `25` | Số thư mỗi lần gọi (1–50) |
| `Ai:Concurrency` | `4` | Số lần gọi chạy cùng lúc (1–8) |
| `Ai:MaxWaitMinutes` | `5` | Thư mới chờ tối đa bấy nhiêu phút để gom đủ một lô |
| `Ai:AutoApplyMinConfidence` | `0.8` | Độ chắc tối thiểu để tự gắn nhãn khi bật Tự gắn nhãn |
| `Ai:OffByDefaultDomains` | `[]` | Ví dụ `["congty.vn"]`. Tài khoản thuộc các domain này mặc định tắt AI (bật lại từng tài khoản được) |
| `PriorityRules:ClaudeLogin` | `Hub/!Claude-Login`, `mail.anthropic.com` | Luật ưu tiên Claude-Login, xem dưới |

## Luật ưu tiên Claude-Login

Thư tiêu đề **"Your secure link to Claude is here"** được gắn nhãn `Hub/!Claude-Login` để tool Fleet xử lý trước. Có hai lớp:

| Lớp | Khi nào chạy | Kiểm thư giả? |
|---|---|---|
| Bộ lọc Gmail (bạn tự tạo, mỗi tài khoản một lần) | Ngay lúc thư tới, kể cả khi Tidybox tắt | Không |
| Tidybox | Mỗi vòng đồng bộ khi đang chạy | Có: chỉ giữ nhãn khi Gmail xác thực đúng domain gửi (DMARC pass); thư giả bị gỡ nhãn |

Với thư này Tidybox không lưu đoạn trích (chứa link đăng nhập), không đọc mã hay link, luật thường không đụng tới; AI chỉ thấy người gửi và tiêu đề.

### Kiểm domain gửi

`FromDomain` mặc định là `mail.anthropic.com`. Muốn kiểm lại:

1. Ở trang đăng nhập Claude, xin một link đăng nhập gửi về một tài khoản đã kết nối.
2. Ở **Tổng quan → Chẩn đoán**, bấm **Kiểm thư Claude-Login**. Kết quả phải có `authServId` = `mx.google.com`, `dmarc` = `pass`, và `dmarcHeaderFrom` trùng `fromDomain`.
3. Khác domain mặc định thì sửa `PriorityRules:ClaudeLogin:FromDomain`, lưu file. Để trống thì luật tắt: không gắn, không gỡ gì.

### Tạo bộ lọc Gmail (mỗi tài khoản)

Nhãn `Hub/!Claude-Login` được Tidybox tự tạo ở vòng đồng bộ đầu tiên sau khi kết nối.

1. Mở Gmail của tài khoản, bấm biểu tượng tuỳ chọn tìm kiếm ở cuối ô tìm kiếm.
2. **From**: `@mail.anthropic.com`. **Subject**: `"Your secure link to Claude is here"`.
3. Bấm **Create filter**, tick **Apply the label**, chọn `Hub/!Claude-Login`, bấm **Create filter**.

### Hợp đồng nhãn với Fleet

- Tên nhãn đọc từ cấu hình `PriorityRules:ClaudeLogin:Label`, mặc định `Hub/!Claude-Login`. Fleet đọc cùng tên từ cấu hình của Fleet; đổi thì đổi cả hai bên, và sửa lại bộ lọc Gmail.
- Fleet tìm nhãn theo id (`labels.list` → `id`), bắt thư mới bằng `history.list` với `labelId` + `messageAdded` và `labelAdded`.
- Nhãn do bộ lọc gắn chỉ là **ứng viên**: Fleet phải tự kiểm `Authentication-Results` đầu tiên (của `mx.google.com`, đúng một `dmarc=pass`, `header.from` và domain của From đúng domain cấu hình), và nhãn vẫn còn trên thư, trước khi xử lý.
- Fleet xử lý xong thì Fleet gỡ nhãn. Tidybox không gỡ nhãn của thư thật, và việc dọn nhãn trống không bao giờ đụng nhãn này.

## Dữ liệu nằm ở đâu

Tất cả trong `%LOCALAPPDATA%\Tidybox\`, ngoài thư mục code:

| File, thư mục | Là gì |
|---|---|
| `tidybox.db` | SQLite: tài khoản, token Google (đã mã hoá), thông tin thư (người gửi, tiêu đề, đoạn trích, nhãn), luật, nhật ký thao tác, kết quả AI |
| `keys\` | Khoá mã hoá token, khoá bằng DPAPI của user Windows |
| `client_secret.json` | OAuth client của bạn |
| `claude-config\` | Đăng nhập Claude riêng của Tidybox |
| `ai\` | Thư mục làm việc rỗng cho các lần gọi Claude |
| `logs\` | Log JSON mỗi ngày một file, giữ 14 file; chỉ có id và con số. Tắt bằng `Tidybox:FileLog:Enabled` |
Muốn để chỗ khác thì đặt `Tidybox:DataDir`, nhưng phải nằm trong thư mục user (`C:\Users\<bạn>\...`): app từ chối chỗ khác để user Windows khác không cài được file vào. Không chép các file này đi nơi khác, không commit (`.gitignore` đã chặn). Xoá `tidybox.db` + `keys\` là mất mọi kết nối, phải kết nối lại.

## Test

```powershell
dotnet test tests/Tidybox.Tests
cd src/Tidybox/ClientApp; npx tsc --noEmit; npm run build
```
