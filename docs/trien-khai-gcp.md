# Chạy Tidybox trên Google Cloud, từng bước

> **Tài liệu tham khảo, chưa triển khai. Tidybox chính thức chạy local** trên máy Windows của người dùng (xem [README](../README.md)); dữ liệu thư chỉ nằm trong máy đó. Tài liệu này ghi lại cách chạy trên VM nếu sau này cần, kèm đánh đổi: dữ liệu thư và token Gmail sẽ nằm trên máy của Google, và có tốn phí.

Hướng dẫn cho người làm lần đầu. Làm lần lượt từ bước 1 tới bước 16; mỗi bước có **Mục đích**, **Lệnh**, **Thành công khi**, **Nếu lỗi**. Lệnh PowerShell chạy trên máy Windows, ở thư mục gốc repo (`C:\src\Tidybox`); lệnh bash chạy trong cửa sổ SSH vào VM.

Sau khi xong: Tidybox chạy 24/7 trên một máy ảo e2-micro của Google, kể cả khi máy bạn tắt. Web không mở ra Internet; bạn mở `http://127.0.0.1:5178` qua một đường hầm SSH, giống lúc chạy trên máy mình. Cách dùng từng màn không đổi: [huong-dan-su-dung.md](huong-dan-su-dung.md).

## Mục lục

- [Trước khi bắt đầu](#trước-khi-bắt-đầu): đánh đổi, chi phí, [so sánh ba phương án mạng](#so-sánh-ba-phương-án-mạng), cần có gì
- Phần A, tài khoản Google Cloud (Sir tự làm): [1. Cài gcloud](#1-cài-gcloud) · [2. Đăng nhập](#2-đăng-nhập-gcloud) · [3. Tạo project riêng](#3-tạo-project-riêng-cho-vm) · [4. Gắn thanh toán](#4-gắn-tài-khoản-thanh-toán) · [5. Cảnh báo ngân sách](#5-đặt-cảnh-báo-ngân-sách) · [6. Bật Compute Engine API](#6-bật-compute-engine-api)
- Phần B, dựng VM: [7. Tạo VM](#7-tạo-vm) · [8. Cài Tidybox lên VM](#8-cài-tidybox-lên-vm) · [9. Kiểm VM](#9-kiểm-vm) · [10. Đăng nhập Claude trên VM](#10-đăng-nhập-claude-trên-vm)
- Phần C, chuyển từ máy Windows: [11. Xuất luật](#11-xuất-luật-từ-tidybox-trên-windows) · [12. Tắt Tidybox Windows](#12-tắt-hẳn-tidybox-trên-windows) · [13. Mở đường hầm](#13-mở-đường-hầm) · [14. Kết nối lại Gmail](#14-kết-nối-lại-các-tài-khoản-gmail) · [15. Nhập luật](#15-nhập-luật-vào-vm) · [16. Kiểm toàn bộ](#16-kiểm-toàn-bộ)
- [Vận hành](#vận-hành): dùng hằng ngày, cập nhật, quay về bản cũ, log, sao lưu, khôi phục
- [Gỡ bỏ toàn bộ](#gỡ-bỏ-toàn-bộ)
- [Bảng lỗi hay gặp](#bảng-lỗi-hay-gặp)

## Trước khi bắt đầu

### Đánh đổi so với chạy trên máy Windows

| | Máy Windows | VM Google Cloud |
|---|---|---|
| Đồng bộ khi máy bạn tắt | Không, thư dồn lại chờ app bật | Có, 24/7 |
| Dữ liệu thư (người gửi, tiêu đề, đoạn trích) và token Gmail | Trong máy bạn | Trên đĩa VM ở trung tâm dữ liệu Google |
| Khoá mã hoá token | Khoá bằng DPAPI của user Windows | File thường, chỉ user `tidybox` trên VM đọc được; đĩa được Google mã hoá |
| Ai vào được web | Chỉ máy bạn | Chỉ ai mở được đường hầm SSH, tức tài khoản Google có quyền trên project |
| AI | 4 lần gọi cùng lúc | 1 lần một lúc (VM có 1 GB RAM), chậm hơn khoảng 4 lần |

Chỉ chạy **một** Tidybox cho cùng các tài khoản Gmail. Hai bản chạy song song sẽ cùng gắn nhãn chồng lên nhau.

### Chi phí (kiểm 14/12/2026)

| Khoản | Giá | Ghi chú |
|---|---|---|
| Máy e2-micro ở `us-west1`, `us-central1` hoặc `us-east1` | Miễn phí (Always Free, 1 máy) | Script dùng `us-central1-a` |
| Đĩa 30 GB **pd-standard** | Miễn phí | Ổ **pd-balanced** (mặc định khi tạo trên console) **không** miễn phí. Script đã chọn pd-standard |
| Dữ liệu ra ngoài 1 GB/tháng | Miễn phí | Tidybox dùng ít hơn nhiều |
| Địa chỉ IPv4 công khai của VM | **0,005 USD/giờ ≈ 3,65 USD/tháng** | Gói miễn phí không có. Chỉ phương án A cần; xem bảng dưới |

Tổng tiền tuỳ phương án mạng. Phương án nào cũng phải gắn thẻ thanh toán.

### So sánh ba phương án mạng

VM cần ra Internet để gọi Gmail API, gọi Claude và tải gói cài đặt. Ba cách, chưa chọn cách nào:

| | A. IPv4 công khai | B. Không IP công khai, Cloud NAT, SSH qua IAP | C. Không IP, không NAT |
|---|---|---|---|
| Chi phí ước tính | ~3,65 USD/tháng | ~1 USD/tháng | 0 |
| Gọi Gmail | Có | Có | Có, qua Private Google Access |
| AI (gọi Claude) | Có | Có | Không |
| Cài Claude Code, gói Debian | Có | Có | Không tải được từ ngoài Google |
| Mở web | Đường hầm SSH | Đường hầm SSH qua IAP | Đường hầm SSH qua IAP |
| Script `deploy/gcp/` | Dựng sẵn theo cách này | Phải sửa `create-vm.ps1` (thêm `--no-address`, tạo Cloud Router và NAT, luật firewall cho IAP) và `tunnel.ps1` (thêm `--tunnel-through-iap`) | Như B nhưng không NAT, bỏ phần cài Claude trong `setup.sh` |

Các bước 1 đến 16 dưới đây viết theo script hiện có, tức phương án A. Dùng B hoặc C thì sửa script trước.

### Cần có trên máy Windows

- Đã làm mục **1. Google Cloud** trong [README](../README.md#1-google-cloud-một-lần): có file `%LOCALAPPDATA%\Tidybox\client_secret.json`. Project chứa OAuth client này **không gắn thanh toán** (README giải thích lý do); VM sẽ nằm ở một project khác.
- .NET SDK 10 và Node.js `20.19+` hoặc `22.12+` (để build bản cho VM). Kiểm: `dotnet --version` ra `10.x`, `node --version` ra `v20.19` trở lên.
- Gói Claude cá nhân (Pro/Max) nếu muốn dùng AI.

### Nếu PowerShell chặn chạy script

Lỗi `running scripts is disabled on this system`: chạy script bằng lệnh có `-ExecutionPolicy Bypass`, chỉ áp cho lần chạy đó, không đổi cài đặt máy:

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy\gcp\create-vm.ps1
```

Các lệnh `.\deploy\gcp\...ps1` bên dưới đều chạy được theo cách này.

## Phần A. Tài khoản Google Cloud

Phần này Sir tự làm: có đăng nhập và thông tin thẻ.

### 1. Cài gcloud

**Mục đích:** công cụ dòng lệnh để tạo và điều khiển VM.

**Lệnh:**

```powershell
winget install Google.CloudSDK
```

Hoặc tải bộ cài ở <https://cloud.google.com/sdk/docs/install> (mục Windows), chạy với tuỳ chọn mặc định. Cài xong **mở cửa sổ PowerShell mới** rồi kiểm:

```powershell
gcloud --version
```

**Thành công khi:** in ra dòng `Google Cloud SDK <số phiên bản>`.

**Nếu lỗi:** `gcloud is not recognized` → chưa mở cửa sổ mới sau khi cài, hoặc bộ cài chưa thêm vào PATH: đăng xuất Windows rồi vào lại.

### 2. Đăng nhập gcloud

**Mục đích:** cho gcloud quyền thay mặt tài khoản Google sẽ sở hữu VM.

**Lệnh:**

```powershell
gcloud auth login
```

Trình duyệt mở trang Google: chọn tài khoản, bấm **Allow**.

**Thành công khi:** PowerShell in `You are now logged in as [email của bạn]`. Kiểm lại: `gcloud auth list` có dấu `*` ở tài khoản đó.

**Nếu lỗi:** trình duyệt không tự mở → copy link PowerShell in ra, dán vào trình duyệt.

### 3. Tạo project riêng cho VM

**Mục đích:** tách VM (có thanh toán) khỏi project chứa OAuth client Gmail (không thanh toán).

**Lệnh** (thay `tidybox-vm-123456` bằng id của bạn: 6 đến 30 ký tự, chữ thường, số, gạch ngang, bắt đầu bằng chữ, duy nhất trên toàn Google):

```powershell
gcloud projects create tidybox-vm-123456 --name "Tidybox VM"
```

```powershell
gcloud config set project tidybox-vm-123456
```

**Thành công khi:** `gcloud config get-value project` in đúng id vừa tạo.

**Nếu lỗi:** `already in use` hoặc `already exists` → id đã có người dùng, đổi số cuối rồi chạy lại.

### 4. Gắn tài khoản thanh toán

**Mục đích:** Compute Engine chỉ bật được khi project có tài khoản thanh toán, kể cả khi chỉ dùng phần miễn phí.

**Trên console:**

1. Mở <https://console.cloud.google.com/billing>.
2. Chưa có tài khoản thanh toán: bấm **Create account** (hoặc **Add billing account**), nhập thông tin thẻ, bấm **Submit and enable billing**.
3. Ở thanh trên cùng, chọn project `Tidybox VM`.
4. Menu ☰ → **Billing**. Trang báo "This project has no billing account": bấm **Link a billing account**, chọn tài khoản, bấm **Set account**.

**Hoặc bằng lệnh** (khi đã có tài khoản thanh toán):

```powershell
gcloud billing accounts list
```

```powershell
gcloud billing projects link tidybox-vm-123456 --billing-account=XXXXXX-XXXXXX-XXXXXX
```

(`XXXXXX-XXXXXX-XXXXXX` là cột `ACCOUNT_ID` của lệnh trước.)

**Thành công khi:** `gcloud billing projects describe tidybox-vm-123456` in `billingEnabled: true`.

**Nếu lỗi:** không gắn được thẻ → xem thông báo của Google trên trang Billing (thẻ bị từ chối, cần xác minh). Phần này chỉ Sir làm được.

### 5. Đặt cảnh báo ngân sách

**Mục đích:** nhận email khi phát sinh tiền. Cảnh báo không tự tắt VM.

**Trên console:**

1. Menu ☰ → **Billing** → **Budgets & alerts** → **Create budget**.
2. **Scope**: mục **Projects** chọn `Tidybox VM`. Bấm **Next**.
3. **Amount**: **Budget type** chọn **Specified amount**, **Target amount** nhập `1`. Bấm **Next**.
4. **Actions**: giữ các mốc 50%, 90%, 100%; tick **Email alerts to billing admins and users**. Bấm **Finish**.

Với phương án A, khoản IPv4 (~3,65 USD/tháng) vượt 1 USD nên tháng nào cũng có email cảnh báo: đó là khoản dự kiến. Muốn chỉ nhận email khi có gì bất thường thì sửa **Target amount** thành `5`.

**Thành công khi:** budget mới hiện trong danh sách **Budgets & alerts**.

### 6. Bật Compute Engine API

**Mục đích:** cho project tạo được VM. Script ở bước 7 cũng tự bật, nhưng làm trước để thấy lỗi thanh toán sớm.

**Lệnh** (mất 1 đến 2 phút):

```powershell
gcloud services enable compute.googleapis.com
```

**Trên console** (thay cho lệnh): menu ☰ → **APIs & Services** → **Library** → tìm **Compute Engine API** → **Enable**.

**Thành công khi:** lệnh kết thúc không lỗi; `gcloud services list --enabled` có dòng `compute.googleapis.com`.

**Nếu lỗi:** `Billing account ... is not found` hoặc `billing must be enabled` → bước 4 chưa xong.

## Phần B. Dựng VM

### 7. Tạo VM

**Mục đích:** tạo máy e2-micro, Debian 12, đĩa 30 GB pd-standard ở `us-central1-a`. Không mở cổng nào cho web.

**Lệnh** (chạy lại không sao: VM đã có thì script bỏ qua):

```powershell
.\deploy\gcp\create-vm.ps1
```

**Thành công khi:** in bảng có `NAME tidybox`, `MACHINE_TYPE e2-micro`, `STATUS RUNNING`, rồi dòng `VM tidybox created in us-central1-a`. Trên console: menu ☰ → **Compute Engine** → **VM instances** thấy `tidybox`.

**Nếu lỗi:**
- `No gcloud project selected` → làm lại lệnh `gcloud config set project` ở bước 3.
- `ZONE_RESOURCE_POOL_EXHAUSTED` hoặc `does not have enough resources` → zone đó tạm hết máy. Chọn zone khác cùng vùng miễn phí, ví dụ `us-central1-b`, đặt cho cửa sổ PowerShell này (các script sau đọc cùng biến):
  ```powershell
  $env:TIDYBOX_ZONE = 'us-central1-b'
  ```
  rồi chạy lại script. Các lệnh `--zone us-central1-a` ở dưới cũng đổi theo.

### 8. Cài Tidybox lên VM

**Mục đích:** build bản Linux trên máy bạn, gửi lên VM và cài: swap 2 GB, user `tidybox`, Claude Code, dịch vụ systemd tự khởi động lại, sao lưu hằng ngày, kèm `client_secret.json`.

**Lệnh** (lần đầu khoảng 5 đến 10 phút):

```powershell
.\deploy\gcp\deploy.ps1 -WithClientSecret
```

Lần đầu gcloud hỏi tạo khoá SSH: bấm Enter để đồng ý, đặt passphrase nếu muốn (gcloud sẽ hỏi lại passphrase mỗi lần kết nối). Script không đụng `wwwroot` trong repo, nên `dotnet watch` đang chạy trên máy bạn không bị ảnh hưởng.

**Thành công khi:** cuối output có lần lượt `tidybox is running`, `== done`, `Deployed. Open the app with deploy/gcp/tunnel.ps1`.

**Nếu lỗi:**
- `dotnet publish failed` → thiếu .NET SDK 10 hoặc code không build; chạy `dotnet build src/Tidybox` để xem lỗi.
- `npm ci failed` / `npm run build failed` → thiếu Node.js hoặc sai phiên bản (xem Cần có).
- `Not found: ...client_secret.json` → chưa có file ở `%LOCALAPPDATA%\Tidybox\` (README mục 1).
- Output in khoảng 40 dòng log rồi dừng → dịch vụ không khởi động được; đọc các dòng đó, hoặc gửi nguyên đoạn đó để được xem.

### 9. Kiểm VM

**Mục đích:** chắc chắn dịch vụ, swap và lịch sao lưu đã chạy trước khi dùng.

**Lệnh:** mở SSH vào VM:

```powershell
gcloud compute ssh tidybox --zone us-central1-a
```

Trong cửa sổ SSH:

```bash
sudo systemctl status tidybox --no-pager
```

```bash
free -h
```

```bash
systemctl list-timers tidybox-backup --no-pager
```

**Thành công khi:**
- `status` có `Active: active (running)`.
- `free -h` có dòng `Swap:` khoảng `2.0Gi`.
- `list-timers` có một dòng `tidybox-backup.timer` với giờ chạy kế tiếp.

Gõ `exit` để thoát SSH.

**Nếu lỗi:** `status` báo `failed` hoặc `activating (auto-restart)` → xem log: `sudo journalctl -u tidybox -n 100 --no-pager`.

### 10. Đăng nhập Claude trên VM

**Mục đích:** cho AI chạy bằng gói Claude cá nhân của bạn. Nút **Đăng nhập Claude** trên web không dùng được trên VM vì máy chủ không có màn hình.

**Lệnh:** mở SSH như bước 9, rồi trong cửa sổ SSH:

```bash
sudo -u tidybox -H env CLAUDE_CONFIG_DIR=/home/tidybox/.local/share/Tidybox/claude-config /home/tidybox/.local/bin/claude auth login --claudeai
```

Lệnh in ra một đường link. Copy link, mở trên trình duyệt máy bạn, đăng nhập bằng tài khoản Claude **cá nhân** (không dùng Team/Enterprise của công ty), bấm **Authorize**. Trang hiện một mã: copy, dán vào cửa sổ SSH, bấm Enter. Xong gõ `exit`.

**Thành công khi:** cửa sổ SSH báo đăng nhập thành công. Kiểm lại:

```bash
sudo -u tidybox -H env CLAUDE_CONFIG_DIR=/home/tidybox/.local/share/Tidybox/claude-config /home/tidybox/.local/bin/claude auth status
```

ra `loggedIn` là `true`.

**Nếu lỗi:** `No such file or directory` ở `/home/tidybox/.local/bin/claude` → Claude Code chưa cài được (mất mạng lúc cài). Chạy lại `.\deploy\gcp\deploy.ps1 -SetupOnly` trên máy Windows.

## Phần C. Chuyển từ máy Windows sang VM

### 11. Xuất luật từ Tidybox trên Windows

**Mục đích:** mang luật và dịch vụ sang VM. Thư đã lưu, kết quả AI và nhật ký không mang sang được; nhãn đã gắn trong Gmail vẫn còn nguyên.

**Lệnh** (Tidybox trên Windows **phải đang chạy**; lệnh chỉ đọc):

```powershell
.\deploy\gcp\migrate-rules.ps1 -Export
```

**Thành công khi:** in `Exported N rules and M services to C:\Users\<bạn>\tidybox-rules.json`.

**Nếu lỗi:** `Unable to connect` → Tidybox trên Windows chưa chạy; bật lên (`dotnet run --project src/Tidybox`) rồi chạy lại.

### 12. Tắt hẳn Tidybox trên Windows

**Mục đích:** tránh hai bản cùng gắn nhãn, và giải phóng cổng 5178 cho đường hầm.

**Cách làm:** ở cửa sổ đang chạy `dotnet run` hoặc `dotnet watch`, bấm **Ctrl+C**. Từ giờ không chạy lại Tidybox trên Windows (trừ khi bỏ VM, xem [Gỡ bỏ toàn bộ](#gỡ-bỏ-toàn-bộ)).

**Thành công khi:** mở <http://127.0.0.1:5178> báo không kết nối được.

### 13. Mở đường hầm

**Mục đích:** nối cổng 5178 trên máy bạn với Tidybox trên VM.

**Lệnh** (để cửa sổ này mở suốt lúc dùng web):

```powershell
.\deploy\gcp\tunnel.ps1
```

**Thành công khi:** in `Tunnel open: http://127.0.0.1:5178` và cửa sổ đứng yên (không về dấu nhắc). Mở <http://127.0.0.1:5178> thấy màn Tổng quan.

**Nếu lỗi:**
- `Port 5178 is already in use` → Tidybox trên Windows còn chạy, làm lại bước 12.
- Trang báo không kết nối được dù đường hầm đang mở → dịch vụ trên VM chưa chạy; kiểm như bước 9.

### 14. Kết nối lại các tài khoản Gmail

**Mục đích:** token cũ trên Windows bị khoá bằng DPAPI của user Windows nên không mang sang được; mỗi tài khoản phải đồng ý lại một lần.

**Cách làm:** trên <http://127.0.0.1:5178> (đường hầm đang mở), màn **Tổng quan** → **Kết nối tài khoản** → đăng nhập Google → màn "Google hasn't verified this app" bấm **Advanced** → **Go to tidybox (unsafe)** → tick quyền Gmail → **Continue**. Lặp lại cho từng tài khoản.

**Thành công khi:** bảng tài khoản ở Tổng quan có đủ các Gmail, cột đồng bộ lần cuối có giờ mới. Mỗi tài khoản có một lượt **nạp thư cũ** ở màn Sắp xếp lại (chỉ đọc Gmail; gắn nhãn khi bạn bấm Áp dụng).

**Nếu lỗi:**
- `redirect_uri_mismatch` hoặc trang lỗi sau khi đồng ý → mở web đúng `http://127.0.0.1:5178` (không dùng `localhost`, không đổi cổng), đường hầm phải đang mở.
- `access_denied` → Gmail đó chưa nằm trong **Test users** của OAuth client (README mục 1, Audience).

### 15. Nhập luật vào VM

**Mục đích:** tạo lại luật và dịch vụ đã xuất ở bước 11, giữ nguyên thứ tự.

**Lệnh** (đường hầm đang mở; dùng một cửa sổ PowerShell khác):

```powershell
.\deploy\gcp\migrate-rules.ps1 -Import
```

**Thành công khi:** in `Imported N rules and M services; order matched.` Màn **Luật** trên web có đủ luật, đúng thứ tự.

Chạy lại không sao: luật trùng tên và dịch vụ trùng domain được bỏ qua. Luật chỉ áp cho vài tài khoản được nối theo email; tài khoản chưa kết nối thì luật đó bị bỏ qua và được liệt kê dưới dòng `Skipped`. Kết nối tài khoản đó rồi chạy lại lệnh.

### 16. Kiểm toàn bộ

**Mục đích:** xác nhận đồng bộ, AI và log chạy được trên VM.

1. Màn **Tổng quan**: không có dòng đỏ "cần kết nối lại"; đồng bộ lần cuối của mỗi tài khoản cách hiện tại dưới 1 phút.
2. Khung **AI phân loại**: bật công tắc AI nếu muốn. Lần đầu Tidybox tự kiểm Claude không nạp tool, MCP, skill hay API key nào rồi mới gửi thư.
3. Mục **Chẩn đoán** (gập sẵn ở Tổng quan): bấm **Gọi thử Gmail API** và **Phân loại 5 thư giả**; cả hai ra kết quả, không báo lỗi.
4. Log trên VM (mở SSH như bước 9):
   ```bash
   sudo ls /home/tidybox/.local/share/Tidybox/logs/
   ```
   ```bash
   sudo tail -n 5 /home/tidybox/.local/share/Tidybox/logs/tidybox-$(date +%Y%m%d).json
   ```
   Thấy file của ngày hôm nay, mỗi dòng là một JSON, chỉ có id và con số.

## Vận hành

### Dùng hằng ngày

```powershell
.\deploy\gcp\tunnel.ps1
```

Để cửa sổ mở rồi vào <http://127.0.0.1:5178>. Đóng cửa sổ thì web đóng; Tidybox trên VM vẫn đồng bộ.

### Cập nhật bản mới

Sau khi code có thay đổi (đã pull hoặc commit):

```powershell
.\deploy\gcp\deploy.ps1
```

**Thành công khi:** cuối output có `tidybox is running`. Đổi cấu hình dịch vụ (ví dụ thêm `Environment=Ai__BatchSize=10` vào `deploy/gcp/tidybox.service`) mà không build lại: `.\deploy\gcp\deploy.ps1 -SetupOnly`.

### Quay về bản trước

Bản trước được giữ ở `/opt/tidybox/app.old`. Trong SSH:

```bash
sudo systemctl stop tidybox && sudo rm -rf /opt/tidybox/app && sudo mv /opt/tidybox/app.old /opt/tidybox/app && sudo systemctl start tidybox
```

### Xem log

- Log dịch vụ (khởi động, lỗi):
  ```powershell
  gcloud compute ssh tidybox --zone us-central1-a --command "sudo journalctl -u tidybox -n 100 --no-pager"
  ```
- File log JSON: `/home/tidybox/.local/share/Tidybox/logs/` trên VM (lệnh xem ở bước 16).

### Sao lưu

- VM tự sao lưu lúc 03:30 giờ VM (UTC, tức 10:30 giờ Việt Nam) vào `/home/tidybox/backups/`, giữ 7 bản. Mỗi bản có database, khoá token và `client_secret.json`.
- Sao lưu ngay:
  ```powershell
  gcloud compute ssh tidybox --zone us-central1-a --command "sudo systemctl start tidybox-backup"
  ```
- Bản trên VM không cứu được khi mất VM. Thỉnh thoảng kéo bản mới nhất về máy:
  ```powershell
  .\deploy\gcp\pull-backup.ps1
  ```
  File về `%USERPROFILE%\TidyboxVmBackups\`. File chứa khoá token **không mã hoá**: chỉ để trong thư mục user, không chép đi nơi khác.

### Khôi phục một bản sao lưu

Trong SSH (thay `<file>` bằng tên file, xem bằng `sudo ls /home/tidybox/backups/`):

```bash
sudo systemctl stop tidybox
sudo -u tidybox bash -c 'cd ~/.local/share/Tidybox && rm -f tidybox.db-wal tidybox.db-shm && tar -xzf ~/backups/<file>'
sudo systemctl start tidybox
```

Khôi phục từ file trên máy Windows: gửi file lên trước bằng `gcloud compute scp <đường dẫn file> tidybox:/tmp/ --zone us-central1-a`, rồi trong SSH `sudo install -o tidybox -g tidybox -m 600 /tmp/<file> /home/tidybox/backups/` và làm như trên.

## Gỡ bỏ toàn bộ

Làm khi không dùng VM nữa, để không bị tính tiền.

1. Kéo bản sao lưu cuối về máy (nếu cần): `.\deploy\gcp\pull-backup.ps1`.
2. Xoá VM (xoá luôn đĩa; mất mọi dữ liệu trên VM, không lấy lại được):
   ```powershell
   gcloud compute instances delete tidybox --zone us-central1-a
   ```
   Gõ `Y` khi được hỏi.
3. Kiểm không còn gì tính tiền: hai lệnh sau phải ra danh sách rỗng.
   ```powershell
   gcloud compute disks list
   ```
   ```powershell
   gcloud compute addresses list
   ```
4. Muốn chắc chắn hơn, xoá cả project (Google giữ 30 ngày rồi xoá hẳn; trong 30 ngày khôi phục được):
   ```powershell
   gcloud projects delete tidybox-vm-123456
   ```
5. Quay lại chạy trên Windows: bật lại Tidybox trên máy (`dotnet run --project src/Tidybox`). Tài khoản nào báo cần kết nối lại thì bấm **Kết nối lại**.

## Bảng lỗi hay gặp

| Thấy gì | Ở bước | Làm gì |
|---|---|---|
| `running scripts is disabled on this system` | Mọi script | Chạy bằng `powershell -ExecutionPolicy Bypass -File <script>` |
| `gcloud is not recognized` | 1 | Mở cửa sổ PowerShell mới; vẫn lỗi thì đăng xuất Windows rồi vào lại |
| `billing must be enabled` | 6, 7 | Làm bước 4 |
| `ZONE_RESOURCE_POOL_EXHAUSTED` | 7 | Đặt `$env:TIDYBOX_ZONE` sang zone khác cùng vùng miễn phí, chạy lại |
| Hỏi passphrase mỗi lần chạy lệnh | 8 trở đi | Bình thường nếu bạn đã đặt passphrase cho khoá SSH |
| `tidybox is running` không xuất hiện, in log rồi dừng | 8 | Đọc log in ra; dịch vụ tự thử lại sau 10 giây |
| `Port 5178 is already in use` | 13 | Tắt Tidybox trên Windows |
| `redirect_uri_mismatch` | 14 | Dùng đúng `http://127.0.0.1:5178`, đường hầm đang mở |
| AI báo chưa đăng nhập | 16 | Làm lại bước 10 |
| AI hay quá giờ, VM chậm | Sau khi chạy | Bình thường với 1 GB RAM; giảm `Ai__BatchSize` (mục Cập nhật bản mới) |
| Email cảnh báo ngân sách | Bất kỳ | Với phương án A, khoản IPv4 là dự kiến; khác thì xem trang Billing, muốn dừng hẳn làm mục Gỡ bỏ toàn bộ |
