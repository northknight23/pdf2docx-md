# pdf2docx&md

[English](README.md) · **Tiếng Việt**

Công cụ có giao diện (WPF, kiểu Windows 11) để chuyển 1 file PDF sang Word (.docx hoặc .doc) trên Windows,
và chia sách thành mỗi chương một file .md để dịch bằng Claude rồi ghép lại thành Word.
Giao diện viết bằng C# (.NET 10); mọi xử lý do Python làm qua `backend.py`.

## Cài đặt

```
py -m pip install -r requirements.txt
```

Cần Python 3.9+ và [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) trên Windows.
Engine *Microsoft Word* và định dạng *.doc* cần cài Microsoft Word.

## Chạy

**Nhấp đúp `PdfToWord.exe`** (cạnh `backend.py`). Muốn có biểu tượng ngoài Desktop: chuột phải `PdfToWord.exe` →
*Show more options* → *Send to* → *Desktop (create shortcut)*.

`PdfToWord.exe` phải nằm trong thư mục tool (hoặc thư mục con của nó) để tìm thấy `backend.py`. App gọi Python bằng
lệnh `py`; nếu máy dùng Python khác, ghi đường dẫn `python.exe` ở trang **Cài đặt → Lệnh Python**.
Thiếu thư viện thì app báo lệnh `pip install` cần chạy.

Sửa code giao diện xong thì build lại exe bằng cách nhấp đúp `build-exe.cmd` (cần .NET 10 SDK).

## Cách dùng

1. **File PDF** — bấm *Chọn...* hoặc dán đường dẫn vào ô rồi nhấn Enter (dấu nháy `"` tự được bỏ).
   App hiện ảnh trang 1, số trang, dung lượng và cảnh báo nếu không tìm thấy lớp chữ (có thể là PDF scan).
2. **Định dạng** — DOCX hoặc DOC (Word 97–2003). Đổi định dạng thì đuôi tên file tự đổi theo.
3. **Engine** — chọn theo mục đích:

   | Engine | Kết quả | Hợp khi |
   |---|---|---|
   | *pdf2docx* | Mỗi trang PDF là một khung cố định trong Word, bố cục giống PDF nhất | Cần bản Word trông y như PDF |
   | *Liền mạch (để dịch)* | Văn bản chảy liên tục: đoạn văn thật, câu bị cắt ngang trang được nối lại, tiêu đề chương thành Heading (dùng được Navigation Pane), ảnh giữ nguyên JPEG gốc; ảnh lớn (bìa, tranh màu, tranh minh hoạ cả trang) mỗi tấm một trang riêng, khổ trang đúng tỉ lệ ảnh (dọc/ngang), ảnh phủ kín trang | Dịch, biên tập, đưa vào AI — sách chữ một cột như light novel |
   | *Microsoft Word* | Dùng tính năng mở PDF của Word, không báo được tiến độ, luôn chuyển cả file | Khi hai engine trên cho kết quả lạ |

4. **Tuỳ chọn**
   - **Bỏ số trang, watermark lặp lại** (mặc định bật): tự tìm các dòng lặp lại ở mép trên/dưới của nhiều trang
     (vd. "Page 12", dòng quảng cáo/watermark, tên sách chạy đầu trang) và bỏ đi. Dùng cho mọi engine.
   - **Giữ bố cục sát PDF** (chỉ pdf2docx, mặc định bật): giãn dòng cố định (*Exactly*) theo đúng PDF để dòng cuối
     trang không bị tràn sang trang mới. Tắt đi nếu định đổi cỡ chữ nhiều trong Word (có thể chồng dòng).
5. **Trang** — *Tất cả* hoặc *Chọn khoảng* (từ/đến); engine Microsoft Word luôn chuyển cả file.
6. **Lưu vào / Tên file** — mặc định là thư mục chứa PDF và tên PDF. Nếu file đã tồn tại app sẽ hỏi ghi đè.
7. **Chuyển đổi** → xong thì bấm **Mở thư mục** để thấy file. **Huỷ** dừng ngay, xoá file dở dang
   và đóng Word chạy ngầm do app mở (Word bạn đang tự mở không bị ảnh hưởng).

Ngôn ngữ giao diện (Tiếng Việt / English) và sáng/tối đổi ở trang **Cài đặt**, có hiệu lực ngay. Ngôn ngữ, thư mục
lưu gần nhất, engine và các tuỳ chọn được nhớ trong `settings.json` cạnh `backend.py`.

Ở mọi engine, font PDF mà Windows không có sẵn (vd. *Liberation Serif* trong PDF xuất từ calibre) được đổi sang
font Windows cùng kích thước ký tự (Times New Roman...) để Word không tự thay bằng font rộng hơn làm tràn trang;
ảnh PNG do pdf2docx tạo được nén lại thành JPEG (file nhẹ hơn nhiều lần).

## Dịch bằng Claude (mỗi chương một file .md)

Trang **Dịch** có ba nút chính (nút *Dịch tự động…* xem mục dưới) và bảng tiến độ từng chương:

1. **Xuất .md theo chương** — đọc PDF như engine *Liền mạch*, rồi tạo thư mục `<tên PDF> - ban dich/`:

   ```
   01 - Table of Contents.md, 02 - Chapter 1 ....md, ...   mỗi chương một file, tải lên Claude để dịch
   _so-tay-dich.md      sổ tay dịch — chép vào phần hướng dẫn của Project trên claude.ai (một lần)
   _huong-dan.txt       các bước làm
   da-dich/             lưu bản dịch Claude trả về vào đây (tên file tuỳ ý)
   anh-goc/             ảnh gốc, tên theo số: 03.jpeg ↔ dòng [[ẢNH 03]] trong file .md
   anh-thay-the/        ảnh mới thay cho ảnh gốc (vd. tranh màu đã Việt hoá)
   _du-lieu/            định dạng để ghép lại (không sửa)
   ```

   Mỗi đoạn cần dịch có mã `[#0001]` ở đầu dòng. Tool ghép theo mã chứ không theo tên file, nên chương dài
   mà Claude trả làm nhiều phần ("tiếp tục") chỉ cần lưu thành nhiều file trong `da-dich/`.
   Xuất lại cùng PDF thì các file gốc được tạo lại, còn `da-dich/` và sổ tay đã sửa được giữ nguyên.

2. **Nhập bản dịch…** — chọn thư mục đó. Tool đọc mọi file trong `da-dich/` (file mới hơn ghi đè file cũ), kiểm tra:
   chương chưa dịch, đoạn bị thiếu, độ dài bất thường, đoạn có thể bị rút gọn, đoạn còn tiếng Anh,
   từ cấm trong mục **Từ cấm** của sổ tay — rồi tạo:
   - `<tên> - tieng Viet.docx` (hoặc .doc): đoạn chưa dịch giữ nguyên văn và **tô vàng**;
   - `_bao-cao-kiem-tra.md`: danh sách vấn đề theo từng chương, kèm mã đoạn.

**Thay ảnh** (vd. tranh màu, bìa đã Việt hoá): lưu ảnh mới vào `anh-thay-the/` với tên **bắt đầu bằng số ảnh**
cần thay (`03.png`, `03 - viet hoa.jpg`), dạng JPG hoặc PNG, rồi bấm *Nhập bản dịch…* lại. Ảnh mới nằm đúng chỗ ảnh
cũ, giữ chiều rộng cũ nhưng theo tỉ lệ của chính nó (không bị méo), tự thu nhỏ nếu vượt khổ trang. Ảnh sai số,
hỏng hoặc không rõ số đều được báo. Không sửa ảnh trong `_du-lieu/` — thư mục đó được tạo lại mỗi lần xuất.

Sổ tay mặc định là `so-tay-dich.md` cạnh `backend.py` — sửa ở trang **Sổ tay** để áp dụng cho các lần xuất sau.

### Dịch tự động (Claude Code CLI)

Thay cho việc tải từng chương lên claude.ai: bấm **Dịch tự động…**, chọn thư mục đã xuất, chọn model
(*opus* hay hơn, *sonnet* nhanh và tốn ít hạn mức hơn). Cần cài Claude Code và đăng nhập một lần
(`claude` → `/login`). Lệnh này dùng **hạn mức gói claude.ai**, không cần API key.

- Tool chỉ dịch các đoạn **chưa có** trong `da-dich/`, mỗi lần gọi khoảng 2000 từ, và lưu ngay thành
  `da-dich/auto-<chương>-<mã>.md`. Bấm **Huỷ** lúc nào cũng được; lần sau bấm lại thì tool dịch tiếp phần còn lại.
- System prompt là `_so-tay-dich.md` của thư mục, cộng thêm quy tắc cho chế độ tự động. Mỗi lần gọi có gửi kèm
  15 đoạn đã dịch ngay trước để giữ đúng xưng hô.
- Claude bỏ sót đoạn nào thì tool gửi dịch lại (tối đa 2 lượt). Hết hạn mức thì tool chờ tới giờ mở lại rồi chạy tiếp.
- Dịch xong, tool tự chạy bước *Nhập bản dịch* để tạo file Word và báo cáo kiểm tra.
- Muốn dịch lại một đoạn: xoá dòng đó khỏi file trong `da-dich/` (hoặc xoá cả file `auto-…`) rồi bấm lại.

## Các trang của giao diện

Giao diện kiểu Windows 11 (thanh điều hướng bên trái, sáng/tối), mã nguồn ở `wpf/`. Chuỗi ngôn ngữ lấy từ `i18n.py`.

- **Thư viện**: danh sách bộ truyện. Mỗi bộ là một thư mục có `_bo-truyen.json` và sổ tay riêng
  `_so-tay-bo-truyen.md`; mọi tập đã xuất nằm bên trong thư mục đó (sâu tối đa 3 cấp) được tự nhận, kèm tiến độ.
  *Thêm bộ truyện…* nhận cả thư mục có sẵn (vd. nơi đang để các tập). Bộ mới có thể bắt đầu từ sổ tay mẫu
  (`so-tay-mau.md`), từ sổ tay mặc định của tool, hoặc chép từ một bộ khác. Khi đang *dùng* một bộ, *Xuất .md* đặt tập
  mới vào thư mục của bộ. Sổ tay `_so-tay-dich.md` trong mỗi tập chỉ là bản sao của sổ tay bộ: tool chép đè mỗi lần
  xuất, dịch tự động hoặc nhập bản dịch (bản cũ đã sửa riêng được giữ một lần dưới tên `_so-tay-dich.ban-cu.md`).
- **Chuyển đổi**: kéo thả PDF vào cửa sổ, chọn engine, định dạng, trang, nơi lưu.
- **Dịch**: bảng tiến độ từng chương (số đoạn đã dịch, cảnh báo kiểm tra), xuất .md, dịch tự động, nhập bản dịch.
  Nháy đúp một chương để mở file .md của chương đó.
  - **Bước 0 – Chọn trang**: bấm *Xuất .md theo chương* sẽ mở lưới ảnh các trang; bấm vào trang (Shift để chọn cả
    đoạn) hoặc gõ `1-4, 150` để bỏ trang. Trang bị bỏ không có trong .md lẫn file Word. Nên chọn **trước khi dịch**:
    đổi danh sách trang sau đó sẽ đánh lại mã đoạn.
  - **Bỏ qua chương**: tick cột *Bỏ qua* — chương đó không dịch (kể cả dịch tự động), không kiểm tra, và bị lược hẳn
    khỏi file Word. Lưu trong `_bo-qua.txt` của thư mục dịch; an toàn với bản dịch đã có.
- **Biên tập**: soát từng chương, mỗi đoạn một dòng *gốc ↔ bản dịch*; sửa trực tiếp, đánh dấu *Đã soát*, lọc đoạn
  có cảnh báo / chưa soát, tìm chữ. *Dịch lại…* gửi riêng đoạn đó cho Claude kèm ghi chú (vd. "tự nhiên hơn"),
  kết quả hiện vào ô để bạn xem rồi mới lưu. Chỗ sửa tay lưu ở `da-dich/_sua-tay.md` và **luôn thắng** mọi bản dịch
  khác (kể cả dịch tự động hay file Claude trả về sau); đoạn đã soát lưu ở `_da-soat.json`. Nháy đúp một chương ở
  trang Dịch để mở thẳng chương đó.
- **Thuật ngữ**: kiểm tra tập đang mở theo sổ tay.
  - *Từ chưa có trong sổ tay*: tên riêng/thuật ngữ viết hoa trong bản tiếng Anh mà sổ tay chưa nhắc tới (nên điền
    **trước khi dịch**). Tên đang được giữ nguyên trong bản dịch bị ẩn mặc định. *Thêm…* ghi thẳng một dòng vào bảng
    Thuật ngữ của sổ tay (sổ tay bộ nếu tập thuộc bộ); *Bỏ qua* lưu vào `_thuat-ngu-bo-qua.txt`.
  - *Thuật ngữ dịch lệch*: đoạn có thuật ngữ trong bảng nhưng bản dịch không dùng cách dịch đã quy định;
    *Xem* mở đúng chương ở trang Biên tập, lọc sẵn theo thuật ngữ.
  - Bảng Thuật ngữ: `| A · B | X · Y |` ghép theo thứ tự; `A, A2` ở cột tiếng Anh = nhiều cách viết của cùng một
    từ (ghi cả **cách viết trong bản tiếng Anh**, vd. `Byt, Beat` → `Beat`); chữ trong ngoặc kép ở cột tiếng Việt
    (`"ma pháp" cũng chấp nhận`) = cách dịch cũng được chấp nhận.
- **Sổ tay**: sửa sổ tay mặc định hoặc sổ tay của thư mục dịch (Ctrl+S để lưu).
- **Ảnh thay thế**: kéo ảnh mới thả vào ô của ảnh gốc; ảnh được chép vào `anh-thay-the/` đúng số
  (ảnh thay cũ được đưa vào Thùng rác).
  - Tên ảnh trong `anh-thay-the/` phải **bắt đầu bằng số** (`03.png`, `03 - viet hoa.jpg`) hoặc dạng `anh 3`,
    `img_003`; tên khác (vd. `FzjcILbWcAocV4G.jpg` tải từ Twitter/X) vào mục **Ảnh chưa gán** thay vì bị đoán số.
  - Ảnh chưa gán được **so nội dung** với ảnh gốc (vân tay ảnh, bền với đổi kích thước/định dạng/chữ Việt hoá) để
    gợi ý "Giống Ảnh 12 (92%)". *Gán* (hoặc *Gán tất cả theo gợi ý*) đổi tên thành `12 - <tên cũ>`; gợi ý sai thì kéo
    ảnh thả vào đúng ô.
  - Ảnh đã gán mà khác hẳn ảnh gốc được đánh dấu *Có thể gán nhầm*; ảnh gốc bị xoá khỏi `anh-goc/` được báo
    *Thiếu file ảnh gốc* (khi nhập, ảnh đó bị bỏ khỏi file Word — xuất lại .md để tạo lại `anh-goc/`).
- **Cài đặt**: ngôn ngữ, sáng/tối, model mặc định, lệnh Python, kiểm tra môi trường.

Sửa giao diện: mở `wpf/PdfToWord.sln` bằng Visual Studio rồi bấm F5. Giao diện nằm trong `wpf/PdfToWord/Views/*.xaml`
(sửa được bằng trình thiết kế của Visual Studio), logic trong `ViewModels/`. Xong thì chạy `build-exe.cmd`.

## Ngôn ngữ của nội dung PDF

Nội dung PDF tiếng Anh, Việt, Nhật, Trung... đều chuyển được vì văn bản là Unicode — ngôn ngữ giao diện
không ảnh hưởng tới nội dung. Chỉ lưu ý:

- PDF scan (chỉ có ảnh) sẽ ra file Word chứa ảnh, không có chữ để sửa (app không làm OCR).
- Một số PDF dùng font mã hoá riêng có thể ra chữ lỗi ở một engine; khi đó thử engine còn lại.
- Chữ dọc (tategaki) của sách Nhật thường không giữ được bố cục dọc.

## Hạn chế cần biết

- *pdf2docx*: Word tự ngắt dòng lại nên có thể khác PDF một chút; trang đầy kín chữ đôi khi tràn 1 dòng sang
  trang mới. Mỗi trang là một khung riêng nên câu bị cắt ngang trang vẫn nằm ở hai đoạn — muốn nối lại hãy dùng
  engine *Liền mạch*.
- *Liền mạch*: dựng lại theo cấu trúc chữ nên không giữ bố cục trang, hình vẽ vector (đường kẻ trang trí) bị bỏ;
  không hợp với bảng biểu hay trang nhiều cột. Nếu chính bản PDF gốc đã ngắt đoạn sai giữa câu, tool giữ nguyên
  (không đoán) để tránh nối nhầm thơ/câu thần chú mỗi dòng một đoạn.

## Cấu trúc

```
PdfToWord.exe     giao diện (nhấp đúp để mở) — build từ wpf/ bằng build-exe.cmd
converter.py      điều phối chuyển đổi, chạy trong process riêng, báo tiến trình qua Queue
reflow.py         engine "Liền mạch (để dịch)": đọc PDF thành mô hình sách + ghi ra Word
translate.py      xuất mỗi chương một file .md để dịch, nhập bản dịch + kiểm tra
editor.py         trang Biên tập: đọc chương gốc ↔ dịch, lưu sửa tay, dịch lại một đoạn
imagematch.py     nhận ra ảnh thay thế ứng với ảnh gốc nào theo nội dung ảnh
terms.py          kiểm tra thuật ngữ: từ mới chưa có trong sổ tay, thuật ngữ dịch lệch
series.py         thư viện bộ truyện: tìm bộ của một tập, sổ tay bộ, danh sách tập
so-tay-mau.md     sổ tay mẫu cho bộ truyện mới
autotranslate.py  dịch tự động các đoạn còn thiếu bằng `claude -p` (Claude Code CLI)
so-tay-dich.md    sổ tay dịch mặc định (xưng hô, thuật ngữ, văn phong, từ cấm)
pdfclean.py       tìm và bỏ số trang/watermark lặp lại
backend.py        cầu nối cho giao diện WPF: chạy job và trả kết quả dạng JSON
wpf/              giao diện WPF (C#, .NET 10)
fonts.py          đổi font PDF sang font Windows tương đương
i18n.py           chuỗi giao diện đa ngôn ngữ (thêm ngôn ngữ = thêm 1 khoá vào STRINGS)
requirements.txt
```

Thử converter không cần giao diện:

```
py converter.py input.pdf output.docx [--engine reflow|word] [--start 5 --end 10] [--flow] [--keep-running] [--cancel-after 3]
```
