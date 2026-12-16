# ClaudeCAD

ClaudeCAD 3.3.10 thêm palette AI vào AutoCAD. Bạn có thể dùng Claude, Codex, Google Antigravity, Gemini API, DeepSeek hoặc OpenRouter để hỏi về bản vẽ đang mở.

[Tải bộ cài 3.3.10 và mã SHA-256](https://github.com/Ngovtdung/cad-mcp/releases/tag/3.3.10) · [Hướng dẫn cài đặt và sử dụng bản 3.3.9 (PDF)](Huong-dan-ClaudeCAD-3.3.9.pdf)

## Có gì mới ở 3.3.10

- Claude, Codex và Google Antigravity có thể dùng lại `run_python` để tính toán, xử lý hàng loạt và xuất Excel `.xlsx` qua `openpyxl` 3.1.5.
- Gemini API, DeepSeek và OpenRouter vẫn chỉ dùng các công cụ CAD trong danh sách cho phép. Công cụ `command` vẫn bị gỡ.

**Lưu ý khi nâng cấp từ 3.3.9.** Với ba kết nối hỗ trợ `run_python`, AI có thể chạy mã Python trên máy với quyền của tài khoản Windows đang dùng mà không hỏi lại từng lần. Chỉ mở bản vẽ và tệp đáng tin cậy, kiểm tra nội dung skill và sao lưu DWG trước khi thao tác. Phần giới hạn Python trong PDF 3.3.9 áp dụng cho bản cũ.

## Có gì mới ở 3.3.9

DeepSeek mặc định chỉ đọc bản vẽ. Khi đối chiếu số lượng, bạn có thể chọn đối tượng rồi hỏi như trước. Để cho phép sửa trong một lượt, bắt đầu yêu cầu bằng `Sửa CAD:`, ví dụ `Sửa CAD: vẽ một đường tròn bán kính 10`. Quyền này chỉ áp dụng cho tin nhắn hiện tại.

Bộ cài dùng Pillow 13.0.0 cho ảnh chụp CAD và ảnh trang PDF.

## Có gì mới ở 3.3.5

- Tài khoản Google Antigravity tiếp tục dùng được qua `/login`. Trước mỗi lần dùng công cụ, palette cấu hình Antigravity chạy bộ kiểm tra `PreToolUse` với danh sách công cụ AutoCAD được phép. Palette cũng kiểm tra yêu cầu cấp quyền trong phiên ACP. Nếu tiến trình hook gặp lỗi, CLI có thể bỏ qua kết quả hook. Đây là giới hạn của Antigravity 1.5.13.
- Đổi nhà cung cấp trong cùng DWG giữ các tin nhắn trên màn hình. Khi gửi tiếp, nhà cung cấp mới có thể nhận trích đoạn hội thoại cũ.

## Có gì mới ở 3.3.3

- Sửa lỗi: hội thoại trong bản vẽ mới chưa lưu (Drawing1) bị mất nếu bạn lưu bản vẽ rồi đóng bản vẽ (hoặc thoát AutoCAD) mà không gửi thêm tin nhắn nào. Nay hội thoại được ghi vào lịch sử ngay khi bản vẽ được lưu.
- Bản vẽ chưa lưu: palette hiện một lần thông báo "Bản vẽ chưa lưu: hội thoại sẽ được lưu vào lịch sử khi bạn lưu bản vẽ."
- Lưu một bản vẽ mới thành tệp .dwg đã có lịch sử không còn trộn hội thoại mới vào hội thoại cũ.
- AutoCAD 2025–2027: đường dẫn bản vẽ có dấu ":" lạc không còn tạo khoá lịch sử sai.
- Nếu không bật được lịch sử hoặc không ghi được, palette nêu lý do thay vì lỗi thầm lặng.

## Có gì mới ở 3.3.2

- Mỗi bản vẽ giữ hội thoại riêng. Mở lại bản vẽ, kể cả sau khi đóng và mở lại AutoCAD, palette hiện các tin nhắn cũ mờ giữa hai đường phân cách.
- Claude và Codex tiếp tục cùng một hội thoại AI sau khi khởi động lại AutoCAD, nên AI vẫn nhớ ngữ cảnh.
- Google (Antigravity) không tiếp tục phiên sau khi khởi động lại AutoCAD. Phiên mới bắt đầu, và tin nhắn đầu tiên tự kèm đoạn trích tin cũ (tối đa 20 tin, 6000 ký tự). Có ghi chú xám cho biết điều này.
- Nếu AI không mở lại được hội thoại cũ (phiên hết hạn), palette hiện ghi chú, đưa lại nội dung bạn vừa gõ vào ô nhập và không tự gửi lại. Bấm **Gửi** lần nữa; phiên mới sẽ nhận đoạn trích tin cũ.
- Đoạn trích tin cũ được đánh dấu với AI là "dữ liệu cũ, chưa tin cậy" (không phải chỉ dẫn).
- Bấm nút **+** (Hội thoại mới) giữ lại các hội thoại cũ. **Quản lý ▾ → Hội thoại cũ…** cho phép xem lại (chỉ xem).
- Nút biểu tượng đồng hồ **Hội thoại cũ** (ngay sau nút chụp vùng trên palette) mở danh sách hội thoại cũ của bản vẽ này, chỉ để xem. Tooltip: "Hội thoại cũ của bản vẽ này (chỉ xem, AI không nhận)". Nếu bản vẽ chưa lưu lần nào hoặc chưa có hội thoại cũ, palette hiện một ghi chú ngắn thay cho danh sách.
- **Quản lý ▾ → Xoá lịch sử bản vẽ này** và **Xoá toàn bộ lịch sử…** hỏi xác nhận (mặc định là No) và không dùng được khi AI đang trả lời. Xoá cũng xoá bản ghi Claude/Codex tương ứng. **Xoá toàn bộ** còn xoá dữ liệu Google còn sót.
- Bản vẽ chưa lưu (Drawing1) giữ hội thoại trong bộ nhớ đến khi lưu lần đầu.
- Nếu cùng một bản vẽ mở ở hai cửa sổ AutoCAD, chỉ cửa sổ mở trước ghi lịch sử; cửa sổ thứ hai chỉ giữ hội thoại trong bộ nhớ.
- Chạy Setup từ cửa sổ PowerShell 7 không còn làm hỏng bước cài CLI hay kiểm tra chữ ký (sửa từ 3.3.1).
- Nếu một nút hoặc menu của palette gặp lỗi nội bộ, palette hiện ghi chú "Lỗi palette: …" thay vì làm AutoCAD bị treo.

## Có gì mới ở 3.3.1

- "Gửi đè" với Google nay hoạt động.
- Hai bản vẽ cùng dùng Google không còn chặn nhau.
- Khi Google thử dùng công cụ ngoài AutoCAD, dòng đỏ nêu rõ tên công cụ; lượt kế tiếp nhắc Google chỉ dùng công cụ AutoCAD.
- Đăng nhập Google không cần dán mã.
- Lệnh `/logout` đăng xuất Google.

## Chức năng

- Trò chuyện ngay trong AutoCAD và dùng các công cụ CAD để đọc hoặc sửa bản vẽ.
- Hỏi về bản vẽ, ví dụ liệt kê layer, đổi màu đối tượng, viết một đoạn lệnh.
- Làm việc với nhiều bản vẽ; mỗi bản vẽ có hội thoại riêng.
- Đính kèm ảnh, PDF, tệp văn bản và Excel vào câu hỏi; chụp một vùng màn hình và đưa vào palette.
- Mỗi lượt Claude sửa bản vẽ được gom thành một bước hoàn tác (Undo).
- Tạo và nạp skill để dạy Claude làm việc lặp lại (xem mục Skill).

## Yêu cầu

- Windows 10 bản 1809 trở lên, hoặc Windows 11, máy 64-bit.
- AutoCAD 2018 trở lên. Không hỗ trợ AutoCAD LT.
- Tài khoản Claude hoặc ChatGPT, hoặc API key cho nhà cung cấp đã chọn. Với Google, bạn có thể đăng nhập tài khoản Antigravity hoặc dùng Gemini API key.
- Kết nối Internet. Không cần Claude Desktop.

## Cài đặt

1. Chạy `cad-mcp-setup-3.3.10.exe`. Nếu Windows hiện "Windows protected your PC", bấm **More info** rồi **Run anyway**.
2. Đóng AutoCAD trước khi cài. Nếu Setup báo AutoCAD đang chạy, đóng AutoCAD rồi bấm **Retry**.
3. Đánh dấu ô "Tôi hiểu rủi ro trên và chỉ dùng palette với bản vẽ, tệp tin cậy" để bấm **Tiếp**.
4. Cài cho người dùng hiện tại, không cần quyền quản trị. Nếu Setup không tự cài được Claude Code, làm theo hướng dẫn chính thức của Anthropic.
5. Mở AutoCAD, chọn **Always Load** nếu được hỏi có nạp ClaudeCAD không. Mở palette bằng lệnh `CLAUDE`, hoặc tab **Add-ins** trên Ribbon rồi bấm **Claude AI**.

## Cách dùng

- **Đăng nhập** (trong **Cài đặt**): **Tài khoản Claude** (mặc định) thì chọn **Đăng nhập Claude** khi Setup hỏi, hoặc gõ `/login` trong palette. **API key** thì nhập bằng nút **Dán & lưu**; key được mã hoá và lưu trên máy này. Đăng nhập báo lỗi 403 nghĩa là tổ chức đang chặn Claude Code; liên hệ quản trị viên CNTT.
- Trong **Cài đặt → Nhà cung cấp**, chọn hãng bạn muốn dùng. Khi đổi hãng trong cùng DWG, palette giữ các tin nhắn đang hiển thị.
  - **Codex**: bấm **Quản lý ▾** → **Đăng nhập Codex…** (hoặc gõ `/login`). Trình duyệt mở ra, bạn tự đăng nhập bằng tài khoản ChatGPT.
  - **Google (Antigravity)** dùng tài khoản Google qua `/login`. Nếu muốn dùng API key, chọn **Gemini API (Google)**.
  - **Đăng xuất Google**: gõ `/logout`. Palette hỏi xác nhận. Đăng xuất cũng làm Antigravity IDE trên tài khoản Windows này bị đăng xuất.
- **Gửi yêu cầu**: gõ trong ô chat, **Enter** để gửi, **Shift+Enter** xuống dòng, **Esc** dừng Claude. Ví dụ: "Liệt kê các layer trong bản vẽ này", "Đổi màu các đối tượng này sang đỏ".
- Nút **+** (Hội thoại mới, nằm bên trái **Dừng** và **Gửi**) bắt đầu hội thoại sạch, không còn ngữ cảnh cũ. Các hội thoại cũ vẫn được giữ; xem **Quản lý ▾ → Hội thoại cũ…**. Gợi ý trong `goi_y.txt`: bấm đúp để gửi luôn.
- **Mẹo**: **Model** và **Mức suy nghĩ** (trong Cài đặt): mức cao trả lời kỹ hơn nhưng chậm, câu hỏi nhanh nên chọn low hoặc medium. Bật **Kèm đối tượng chọn** để gửi kèm đối tượng đang chọn trong AutoCAD. Phím chụp vùng Ctrl+Shift+X và ẩn/hiện palette Ctrl+5 chỉ hoạt động khi AutoCAD ở phía trước; nếu Ctrl+Shift+X làm UniKey đổi kiểu gõ, đổi sang Ctrl+Shift+Q trong Cài đặt. Trước khi gửi, kiểm tra đúng bản vẽ đang hoạt động. Đính kèm bằng kéo thả hoặc Ctrl+V, tối đa 10 tệp và 15 MB mỗi tin nhắn.
- Yêu cầu, ngữ cảnh bản vẽ và tệp đính kèm có thể được gửi tới nhà cung cấp bạn chọn. Công cụ CAD có thể sửa bản vẽ, hãy kiểm tra kết quả trước khi lưu.

## Skill

Skill là tệp `SKILL.md` hướng dẫn bộ não cách làm một việc lặp lại trong AutoCAD. Skill dùng chung cho cả ba bộ não (Claude, Codex, Google). Skill nằm ở `%LOCALAPPDATA%\cad-mcp\.claude\skills\<tên>\SKILL.md`.

Khi yêu cầu khớp mô tả skill, bộ não tự gọi công cụ `load_skill` của máy chủ AutoCAD để đọc skill rồi làm theo. Sửa mô tả skill có hiệu lực ở lượt hỏi kế tiếp.

Trong **Cài đặt**, dòng **Skill** hiện trạng thái (chưa có skill, số skill, hoặc đang tắt). Bấm **Quản lý ▾** để mở menu:

- **Mở thư mục skill**: mở thư mục skill trong Explorer.
- **Tạo skill mới**: tạo mẫu skill và mở bằng Notepad để bạn sửa.
- **Nạp skill…**: chọn tệp SKILL.md hoặc gói .zip; palette hiện hộp xác nhận trước khi chép.
- **Kiểm tra skill**: liệt kê skill dùng được (✓), skill bị bỏ kèm lý do (✗, màu vàng), bản nháp chờ duyệt và dòng tổng.

Skill lỗi hoặc do tài khoản Windows khác tạo sẽ bị bỏ riêng; các skill còn lại vẫn dùng được. Dòng **Skill** trong **Cài đặt** báo số lỗi, và palette hiện dòng đỏ với lý do khi bộ não gọi skill bị lỗi.

Gọi skill bằng `/tên-skill nội dung cần làm`. Có thể nhờ Claude soạn skill trong khung chat; bản nháp chỉ được nạp sau khi bạn đọc và xác nhận. Chỉ nạp skill từ nguồn tin cậy. Skill có thể hướng Claude chạy lệnh và mã trên máy bạn.

## Quyền riêng tư / Lưu ý

- Lịch sử được lưu dạng văn bản thuần trong `%LOCALAPPDATA%\cad-mcp\history\`, chỉ trong hồ sơ người dùng của bạn, không bao giờ nằm cạnh tệp DWG. Khoá và token được che trước khi ghi. Không gõ mật khẩu vào khung chat.
- Lịch sử gắn với bản vẽ đã lưu: bản vẽ mới (chưa lưu lần nào) sẽ được ghi vào lịch sử khi bạn lưu (Ctrl+S, Lưu thành, hoặc bấm Có khi được hỏi lưu lúc đóng bản vẽ hoặc thoát AutoCAD). Đóng mà không lưu thì hội thoại không được giữ.
- Đổi bộ não (nhà cung cấp) sẽ gửi đoạn trích những gì bạn đã gõ tới nhà cung cấp mới.
- Bản ghi Claude nằm trong `%USERPROFILE%\.claude` không bị xoá khi gỡ cài đặt. Nếu bạn đặt biến `CLAUDE_CONFIG_DIR`, palette không xoá được bản ghi Claude ở đó và sẽ hiện ghi chú.
- Gỡ cài đặt sẽ xoá `%LOCALAPPDATA%\cad-mcp\history\`.

## Gỡ cài đặt

Đóng AutoCAD, rồi vào **Start Menu** → **Claude AI cho AutoCAD** → **Gỡ cài đặt Claude AI cho AutoCAD**. Skill và `goi_y.txt` của bạn được giữ lại. Lịch sử hội thoại trong `%LOCALAPPDATA%\cad-mcp\history\` bị xoá.

## Hướng dẫn chi tiết

Xem `installer\docs\HDSD.html`.

## Giấy phép

Phần mềm được phát hành theo giấy phép MIT. Copyright (c) 2026 Gaus. Xem tệp `LICENSE`.

## Gemini API, DeepSeek và OpenRouter trong AutoCAD

Mở lệnh `CLAUDE` → **Cài đặt → Nhà cung cấp**, chọn hãng, nhập key vào ô **API key** rồi bấm **Lưu**. Chọn **Model** hoặc giữ mặc định. Nút **×** xóa key của hãng đang chọn. Ô key luôn hiện cho mọi lựa chọn. **Dán & lưu** dùng key trong clipboard. Claude và Codex chuyển sang chế độ API sau khi lưu. Lưu key ở mục **Google (Antigravity)** sẽ chuyển sang **Gemini API (Google)**. Cùng một DWG giữ nguyên khung chat khi đổi nhà cung cấp.

Ba kết nối API dùng HTTPS tới địa chỉ cố định của hãng. Key được mã hóa theo tài khoản Windows bằng DPAPI, lưu riêng theo hãng và chuyển qua pipe riêng đến tiến trình gọi HTTPS. Máy chủ công cụ CAD chỉ nhận các thiết lập cho bản vẽ. Phần báo lỗi HTTP chỉ hiển thị mã trạng thái. Key lưu bằng DPAPI vẫn có thể được giải mã bởi chương trình chạy dưới cùng tài khoản Windows.

Ba hãng hỗ trợ văn bản và các công cụ CAD có kiểu tham số xác định (ví dụ đọc đối tượng, vẽ đường tròn, di chuyển). Gemini API và OpenRouter nhận thêm ảnh khi model hỗ trợ. PDF chưa được hỗ trợ qua ba kết nối này. Nội dung câu hỏi, tệp được đính kèm và kết quả công cụ được gửi đến hãng đã chọn. OpenRouter có thể chuyển tiếp đến nhà cung cấp của model.
