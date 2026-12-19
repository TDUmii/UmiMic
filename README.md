# Umi Mic 1.3.0

Ứng dụng Windows x64 để tăng tiếng mic khi gọi điện và tăng âm thanh phát qua loa hoặc tai nghe. Hai đường âm thanh có nút bật riêng. Bạn có thể chỉnh mức tăng ngay khi đang nói hoặc đang nghe.

**[Tải Standalone cho Windows x64](https://github.com/TDUmii/UmiMic/releases/download/v1.3.0/UmiMic-1.3.0-standalone-win-x64.zip)** · [Tải Lite](https://github.com/TDUmii/UmiMic/releases/download/v1.3.0/UmiMic-1.3.0-lite-win-x64.zip) · [Tất cả phiên bản](https://github.com/TDUmii/UmiMic/releases) · [Hướng dẫn sử dụng](HUONG-DAN.txt)

Giải nén ZIP vào thư mục có quyền ghi, rồi mở **UmiMic.exe**. Standalone đi kèm bộ chạy .NET. Lite dùng .NET Desktop Runtime 8 x64 đã cài trên máy. Cả hai đều xử lý âm thanh ngay trên máy và khởi động với mic, loa ở trạng thái tắt.

<p>
  <img src="assets/main.png" width="365" alt="Mức tăng mic và lựa chọn giọng ấm">
  <img src="assets/speakers.png" width="365" alt="Loa stereo với Rõ lời, cân bằng và cân âm lượng">
</p>

## Dùng ngay

| Bạn muốn | Thao tác | Thiết bị cần có |
| --- | --- | --- |
| Người khác nghe bạn rõ hơn | Trong **Mic**, chọn mic thật, thử 300–400% và bấm **Bật tăng mic**. Chọn **CABLE Output** làm mic trong ứng dụng gọi. | Mic thật và [VB-CABLE](https://vb-audio.com/Cable/) |
| Thử giọng trước khi gọi | Tắt tăng mic, bấm **Thử giọng**, chờ một giây rồi nói một câu. Nghe lại bằng tai nghe. | Mic thật và đầu ra vật lý |
| Nghe to hơn hoặc rõ lời hơn | Trong **Loa**, chọn loa thật, bắt đầu ở 100%, bấm **Bật tăng loa** rồi tăng dần. | Loa hoặc tai nghe thật và **Steam Streaming Speakers** của Steam Remote Play |
| Kiểm tra phiên bản | Chọn **Cập nhật → Kiểm tra cập nhật**. Bạn quyết định khi nào cài. | Mạng để truy cập GitHub |

Ứng dụng không cài trình điều khiển. Thiếu Steam Streaming Speakers vẫn dùng được mic. Thiếu VB-CABLE vẫn dùng được loa và thử giọng riêng. Bấm **F1** để xem hướng dẫn. Khi cửa sổ có tiêu điểm, **Ctrl+M** điều khiển mic và **Ctrl+L** điều khiển loa. Nút thu nhỏ giữ app ở khay hệ thống. Nhấn **×** để dừng cả hai và thoát.

## Mic và chất giọng

- **Ưu tiên giọng nói** giảm tiếng gió, quạt và tạp âm trong khoảng nghỉ. Bộ lọc không phân biệt người nói chính với người nói bên cạnh. Giọng khác hoặc nhạc có lời vẫn có thể lọt qua.
- **Tự nhiên** giữ màu giọng. **Ấm hơn** thêm độ đầy và làm dịu âm sắc, giữ cao độ. **Trầm hơn** hạ cao độ phần có giọng và giữ nhịp nói. Hãy thử 35–50%. Mức tối đa hạ khoảng 3 bán âm.
- **Thử giọng** thu 5 giây vào bộ nhớ. So sánh giọng gốc, bản tăng chưa lọc và bản đã xử lý. Chuyển chất giọng hoặc kéo cường độ trong lúc nghe. **Dùng giọng này** lưu lựa chọn, **Esc** bỏ thay đổi. Nút có số phần trăm gợi ý cũng áp dụng mức tăng mới.

Khi dừng tăng mic, tín hiệu vào CABLE Output cũng dừng. Chọn lại mic thật trong phần mềm gọi nếu muốn tiếp tục nói. App không tự đổi mic mặc định Windows và không đưa tiếng mic trực tiếp ra loa.

## Loa và tai nghe

**Tự chuyển đầu ra Windows** tạm đưa các ứng dụng dùng loa mặc định qua Steam Streaming Speakers. Umi Mic nhận tín hiệu stereo từ thiết bị ảo này và phát ra thiết bị vật lý bạn đã chọn. Khi tắt hoặc thoát, app khôi phục các đầu ra còn trỏ tới loa ảo. Nếu bạn vừa chọn một thiết bị khác, app giữ lựa chọn đó. Tai nghe liên lạc riêng được giữ nguyên.

Muốn tăng riêng một ứng dụng, bỏ chọn **Tự chuyển đầu ra Windows** rồi bật loa. Mở **Bộ trộn Windows** và chọn **Steam Streaming Speakers** cho ứng dụng cần tăng. Khi dừng, trả đầu ra riêng đó về **Mặc định**. Đây cũng là cách dùng khi Windows không cho phép chuyển tự động. Tính năng chuyển tự động sử dụng giao diện Windows IPolicyConfig không được công bố chính thức, nên khả năng tương thích có thể khác giữa các máy.

- **Tự nhiên**, **Rõ lời** và **Bass ấm** lần lượt giữ âm gốc, nhấn hội thoại hoặc nhấn tiếng trầm. **Cân âm lượng** giảm chênh lệch giữa đoạn nhỏ và lớn.
- **Thử loa trái / phải** phát hai nốt nhẹ khi bạn bấm. Chỉnh thanh cân bằng rồi bấm vào số bên cạnh để trở về giữa.
- Nếu loa vẫn im, kiểm tra hai thanh L/R, âm lượng của cả loa ảo và loa thật, rồi kiểm tra ứng dụng phát có ghim vào thiết bị khác hay không. Một số ứng dụng cần mở lại sau khi đổi đầu ra.
- Không dùng đồng thời với phiên Steam Remote Play. Không chọn Steam Streaming Microphone hoặc CABLE Input làm loa nghe. Nếu app bị ngắt đột ngột, mở lại để khôi phục đầu ra. Bạn cũng có thể chọn loa thật trong **Cài đặt Windows → Hệ thống → Âm thanh**.

Mức 200% tương ứng hệ số biên độ 2 lần trước giới hạn đỉnh. Độ to cảm nhận còn phụ thuộc vào bản thu, phần cứng, âm lượng hệ thống và hiệu ứng đang chọn. Khi dùng tai nghe, giảm âm lượng nghe trước khi thử. Nếu thấy báo hạ đỉnh liên tục, hãy giảm mức tăng.

<p>
  <img src="assets/trial.png" width="365" alt="Nghe thử riêng và chỉnh độ trầm">
  <img src="assets/updates.png" width="365" alt="Kiểm tra cập nhật theo yêu cầu">
</p>

## Cập nhật và quyền riêng tư

Từ 1.3.0, bấm **Kiểm tra cập nhật** để tra bản phát hành ổn định trên GitHub. Nếu có phiên bản mới, bấm **Tải và cài đặt** khi mic, loa và thử giọng đều đã dừng. Có thể huỷ khi đang tải. Ứng dụng giữ đúng loại Lite hoặc Standalone, đối chiếu chữ ký ECDSA P-256 của thông tin cập nhật và mã SHA-256 của ZIP và tệp thực thi trước khi thay thế, rồi tự mở lại. Bản 1.2.0 trở về trước cần tải ZIP mới lần đầu.

- Tệp thực thi chưa ký Authenticode. Chữ ký của thông tin cập nhật được kiểm tra bên trong Umi Mic.
- Âm thanh được xử lý cục bộ. Phiên thử không gửi vào CABLE và được xoá khỏi bộ nhớ khi quay lại. App không gửi âm thanh hay thiết lập cho máy chủ cập nhật. Yêu cầu kiểm tra và tải bản mới sử dụng HTTPS đến GitHub và máy chủ phân phối của GitHub.
- Thiết lập nằm trong `%LOCALAPPDATA%\UmiMic\settings.json`. Khi chuyển loa tự động, `speaker-restore.json` lưu các đầu ra cần khôi phục. Bộ lọc RNNoise được giải nén và kiểm tra mã băm trong thư mục `lib` cùng vị trí.

## Xử lý tín hiệu

**Mic** đi từ WASAPI sang mono 48 kHz, lọc thông cao 72 Hz, giảm ồn, chỉnh chất giọng, tăng 100–1000%, giới hạn đỉnh 0,84, rồi qua CABLE Input đến CABLE Output. RNNoise 0.2 chạy ở 48 kHz và [Silero VAD](https://github.com/snakers4/silero-vad/tree/446da2ad95fc90d67a3b12e12ea3f5410b9b3ec4) ở 16 kHz. Bộ xử lý giữ trước 50 ms cho nhận diện giọng và 2,5 ms cho giới hạn đỉnh. Khi hạ cao độ, vị trí đọc có thể dịch thêm khoảng 21,3 ms.

**Loa** lấy âm thanh bằng [WASAPI loopback](https://learn.microsoft.com/en-us/windows/win32/coreaudio/loopback-recording) từ đúng đầu ra ảo. Bộ xử lý stereo 48 kHz chỉnh EQ, cân bằng, khuếch đại 100–400%, cân âm lượng và giới hạn đỉnh chung ở 0,88 để giữ tương quan hai kênh. Hàng đợi bù sai lệch giữa đồng hồ thiết bị. Độ trễ thực tế còn phụ thuộc Windows, trình điều khiển và thiết bị.

## Dựng từ mã nguồn

Dùng Windows x64, .NET SDK 8, PowerShell 7, tar và MinGW-w64 GCC x64. Chạy từ thư mục dự án.

~~~powershell
.\tools\publish.ps1 -Stage
.\tools\publish.ps1 -Stage -Standalone
.\tools\verify-release.ps1 -Stage -PackagesOnly
~~~

Lần đầu, script tải [RNNoise 0.2 từ Xiph](https://github.com/xiph/rnnoise/releases/tag/v0.2), đối chiếu SHA-256 rồi biên dịch. [NAudio.Wasapi](https://github.com/naudio/NAudio) đến từ NuGet. Trọng số Silero 16 kHz có sẵn trong `assets/silero-16k.bin`. Script `tools/prepare-vad.py` dùng PyTorch và NumPy nếu cần tái tạo. Giấy phép bên thứ ba nằm trong [licenses](licenses) và màn hình trợ giúp.

Các gói thử nằm trong `build/stage-1.3.0`. Bỏ `-Stage` để dựng vào `release`. Chạy `tools/verify-release.ps1 -Stage -AlsoCheckStandalone` khi không có phiên Umi Mic nào đang mở để thử cả hai tệp thực thi.

### Kiểm thử

~~~powershell
dotnet test tests\UmiMic.Tests -c Release
$check = '.\tests\UmiMic.Check\bin\Release\net8.0-windows\win-x64\UmiMic.Check.exe'
& $check devices
& $check bench
& $check ui .\build\screens
& $check speaker
~~~

Kiểm thử đơn vị dùng tín hiệu tổng hợp. Kiểm tra giao diện cần thiết bị mic và VB-CABLE hiện diện để đọc danh sách, dùng tín hiệu giả lập, không mở mic thật. Lệnh `speaker` gửi tín hiệu nhỏ vào Steam Streaming Speakers khi thiết bị ảo đang rảnh, đo trong bộ nhớ và kiểm tra các thiết bị mặc định không đổi.

Các kiểm tra thiết bị sau chỉ nên chạy khi đã chủ động chọn thử và không trong cuộc gọi. `meter` mở mic thật. `cable` phát tín hiệu thử vào VB-CABLE. `realtime 30` dùng nhịp thu USB và thay mẫu bằng tín hiệu tổng hợp trước khi xử lý. `speaker-usb --switch-for-3s-at-100 --preview` tạm chuyển đầu ra Windows, thử hai kênh trên loa USB mặc định ở mức 100% rồi trả lại.

Hai trang nghe thử ngoại tuyến có thể tạo cục bộ bằng [build-comparison.py](tools/build-comparison.py) sau khi chuẩn bị đúng ba WAV trong `build/quality` theo tên và mã SHA-256 trong script. Nguồn và ghi công có trong [mẫu so sánh](tools/comparison.html) và [mẫu chất giọng](tools/tones.html). Tệp âm thanh không đi kèm kho mã nguồn.

### Phát hành bản cập nhật

Người duy trì có khóa phát hành tương ứng với `assets/update-public.txt` chạy các lệnh sau khi dựng cả hai gói.

~~~powershell
.\tools\sign-release.ps1 -Stage
& $check verify-update .\build\stage-1.3.0
~~~

Script ký dùng khóa trong Windows CNG của người phát hành. Chỉ khóa công khai đi kèm mã nguồn. Đăng hai ZIP, `SHA256SUMS.txt` và `UmiMic-update.json` trong cùng bản phát hành ổn định có thẻ khớp phiên bản. Sau khi phát hành, chạy `& $check check-update .\build\download-check` để kiểm tra và tải lại cả hai gói qua chính dịch vụ cập nhật của ứng dụng.
