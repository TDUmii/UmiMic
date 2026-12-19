# Umi Mic 1.2.0

Ứng dụng Windows x64 tăng biên độ mic cho cuộc gọi. Mở **UmiMic.exe**, chọn mic thật, kéo thanh phần trăm rồi nhấn **Bật tăng mic**. Trong ứng dụng gọi, chọn **CABLE Output (VB-Audio Virtual Cable)** làm mic. Xem thêm [hướng dẫn sử dụng](HUONG-DAN.txt).

![Cửa sổ Umi Mic](assets/main.png)

## Chọn chất giọng

Mở [mẫu tiếng Việt ngoại tuyến](release/Nghe-thu-chat-giong.html) và nhấn **Phát** để so sánh ba chế độ ở cùng vị trí trong câu. Chỉ bản nghe thử dùng các mốc 25%. Trong app, thanh nhỏ chỉnh từng 1%, độc lập với mức tăng âm.

| Chế độ | Tác dụng | Gợi ý |
| --- | --- | --- |
| Tự nhiên | Giữ đường tiếng của bản 1.1.0 | Chọn để bỏ hiệu ứng |
| Ấm hơn | Làm đầy dải trung trầm và dịu bớt âm sắc, giữ cao độ | Thử 50% |
| Trầm hơn | Hạ cao độ phần có giọng và bổ sung chút ấm, giữ nhịp nói | Thử 35–50%, tối đa 3 bán âm |

Có thể đổi ngay khi gọi. Khi không gọi, tắt tăng mic và chọn **Thử giọng** để nghe chính mình. Sau khi thu 5 giây, nhấn nút nghe bên phải rồi chuyển giọng hoặc kéo thanh nhỏ ngay trong lúc phát. **Dùng giọng này** lưu lựa chọn, còn **Esc** bỏ thay đổi. Nút có số phần trăm gợi ý cũng thay đổi mức tăng mic.

![Thử giọng trầm](assets/trial.png)

## Nghe thử trước và sau lọc

Mở [bản nghe thử ngoại tuyến](release/Nghe-thu-Umi-Mic.html) bằng trình duyệt, nhấn **Phát** rồi chuyển giữa **Chưa lọc** và **Đã lọc**. Cả hai bản dùng cùng một câu tiếng Việt có lẫn tiếng gió, tiếng gõ phím và tiếng ù, cùng mức 373% và cùng vị trí phát. Mẫu này dùng âm thanh công khai, không cần truy cập mic và không thay đổi mức âm đang dùng. Nguồn và giấy phép nằm ở cuối trang.

Để so sánh bằng giọng của bạn, hãy chọn **Tắt tăng mic** khi đã kết thúc cuộc gọi, rồi chọn **Thử giọng**. App giữ mẫu trong bộ nhớ đến khi bạn quay lại.

## Dòng tín hiệu

Mic thật → WASAPI chế độ chia sẻ → mono 48 kHz → lọc thông cao 72 Hz → Ưu tiên giọng nói → chỉnh chất giọng → tăng 100–1000% → giới hạn đỉnh → hàng đợi bù chênh lệch đồng hồ → CABLE Input → CABLE Output.

**Ấm hơn** dùng bộ cân bằng tại 77, 207, 580 và 7150 Hz để thêm độ đầy và hạn chế tiếng ù. **Trầm hơn** ước lượng chu kỳ giọng, dịch cao độ trên phần có tính tuần hoàn rồi ghép chồng các đoạn sóng. Mức 50% tương ứng với khoảng 1,5 bán âm. Giọng thì thầm và phụ âm vô thanh có thể ít thay đổi. Khi bật lọc, hiệu ứng chỉ được áp dụng khi bộ nhận diện đủ tin cậy. Khi tắt lọc, hiệu ứng có thể tác động lên cả âm nền.

**Ưu tiên giọng nói** điều chỉnh bộ lọc tần số thấp theo mức ù, chạy RNNoise 0.2 ở 48 kHz và dùng [Silero VAD](https://github.com/snakers4/silero-vad/tree/446da2ad95fc90d67a3b12e12ea3f5410b9b3ec4) ở 16 kHz để phân biệt khoảng nói với tiếng nền. App điều chỉnh mức giữ phụ âm theo tiếng ồn đo được và giảm âm dần sau khi dứt câu. Chế độ này không nhận diện chủ giọng. Tiếng người xung quanh, nhạc có lời và một số tiếng động giống giọng nói vẫn có thể lọt qua.

Hai đường tín hiệu được căn thẳng hàng để chuyển chế độ khi đang gọi. Bộ xử lý giữ trước 50 ms âm thanh cho nhận diện giọng và 2,5 ms cho giới hạn đỉnh. Khi hạ giọng, vị trí đọc dịch thêm tối đa khoảng 21,3 ms trong bộ đệm, không kéo dài câu nói. Độ trễ thực tế còn phụ thuộc thiết bị, Windows, VB-CABLE và ứng dụng gọi. Phần trăm tăng mic là hệ số khuếch đại tuyến tính trước khi giới hạn đỉnh ở 0,84.

Mở app luôn bắt đầu ở trạng thái tắt. Không thay đổi endpoint mặc định, mức âm lượng Windows, thiết lập mic của ứng dụng khác, registry hay cấu hình tự khởi động. Nếu mic đã lưu bị rút, người dùng chọn lại mic trước khi phát. Không phát trực tiếp mic ra loa. Không tự cài driver.

Bản thử riêng dài 5 giây. Chế độ thử không mở CABLE Input. **Chưa lọc** chỉ tăng âm. Nút nghe bên phải áp dụng cả chất giọng đang chọn và tuỳ chọn lọc. Cả hai dùng cùng hệ số khuếch đại và giới hạn đỉnh. App chỉ phát lại qua loa mặc định khi người dùng yêu cầu. Bộ gợi ý dùng các khung có giọng nói khi bật lọc. Bản thử nằm trong bộ nhớ và bị xoá khi quay lại. Máy lưu ID thiết bị, mức tăng, lọc ồn, chế độ giọng, cường độ và thư viện RNNoise có kiểm tra SHA-256 trong thư mục dữ liệu người dùng UmiMic.

## Biên dịch

Dùng Windows x64, .NET SDK 8, PowerShell 7, tar và MinGW-w64 GCC x64. Chạy từ thư mục dự án.

~~~powershell
.\tools\publish.ps1
.\tools\publish.ps1 -Standalone
~~~

Lần dựng đầu tải gói mã nguồn [RNNoise 0.2 từ Xiph](https://github.com/xiph/rnnoise/releases/tag/v0.2), đối chiếu SHA-256 rồi biên dịch cho x64 có lựa chọn SSE4.1 và AVX2 lúc chạy. [NAudio.Wasapi 2.4.0](https://github.com/naudio/NAudio) đến từ NuGet. Giấy phép đi kèm trong thư mục licenses và màn hình trợ giúp. [VB-CABLE](https://vb-audio.com/Cable/) do nhà sản xuất cung cấp riêng.

- **release/lite** chứa file duy nhất để chạy trên máy có .NET Desktop Runtime 8 x64.
- **release/standalone** gồm bộ chạy .NET. Cả hai bản dùng cùng bộ xử lý và cần VB-CABLE để chuyển giọng vào ứng dụng gọi.
- Bản dựng chưa ký Authenticode.

Trọng số Silero 16 kHz nằm trong `assets/silero-16k.bin` theo giấy phép MIT. `tools/prepare-vad.py` dùng PyTorch và NumPy để tái tạo tài nguyên từ bản gốc đã ghim mã băm, chỉ cần khi muốn tạo lại trọng số. Ứng dụng chạy suy luận C# cục bộ bằng SIMD. Không cần Python, GPU hoặc dịch vụ ngoài khi dùng app.

Thêm `-Stage` vào lệnh đóng gói để dựng trong thư mục riêng khi phiên bản trước đang chạy. Dùng `tools/verify-release.ps1 -Stage -PackagesOnly` để kiểm tra hai tệp ZIP mà không đụng tới phiên gọi.

## Kiểm thử

~~~powershell
rtk dotnet test tests\UmiMic.Tests -c Release
$check = '.\tests\UmiMic.Check\bin\Release\net8.0-windows\win-x64\UmiMic.Check.exe'
& $check devices
& $check bench
& $check meter
& $check ui .\build\screens
& $check cable
& $check realtime 30
~~~

Các kiểm thử đơn vị chạy với tín hiệu tổng hợp, không mở thiết bị. Lệnh meter mở mic thật trong thời gian ngắn, chỉ lấy số liệu trong bộ nhớ. Lệnh ui dùng cửa sổ riêng ngoài vùng hiển thị và nguồn âm tổng hợp, không mở mic hay định tuyến âm vào CABLE. Lệnh cable phát tín hiệu thử nhỏ vào VB-CABLE khi kênh không được ứng dụng khác sử dụng, đo lại mức tăng, độ ấm và cao độ. Lệnh realtime dùng nhịp thu USB và thay toàn bộ mẫu thật bằng sóng thử trước DSP, sau đó đo lại tại CABLE Output. Nếu có ứng dụng khác sử dụng cáp, kiểm thử sẽ dừng. Không dùng hai lệnh kiểm tra cáp khi đang thực hiện cuộc gọi qua cáp.
