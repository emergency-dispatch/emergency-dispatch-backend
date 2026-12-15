# 📘 TÀI LIỆU TÍCH HỢP BACKEND API — DÀNH CHO ĐỘI NGŨ FRONTEND & MOBILE

> **Dự án**: Hệ thống Điều phối và Quản lý Đội cứu hộ Khẩn cấp theo Thời gian thực (Real-time Emergency Response & Dispatch Management System)  
> **Phiên bản API**: v1.1 (Clean Architecture - .NET 9.0)  
> **Cơ sở dữ liệu**: Neon PostgreSQL Cloud  
> **Mô hình AI**: Qwen2.5-VL-3B LoRA (Local GPU) → fallback Qwen3-VL 32B (`qwen/qwen3-vl-32b-instruct`, OpenRouter)

> ⚠️ **Quy ước link (cập nhật 21/10/2026)**: Toàn bộ API dùng **một tiền tố duy nhất `/api/...`**. Các link cũ `/api/v1/...` và `/api/RescueUnits/...` **đã bị xóa** — gọi vào sẽ trả về `404`. Bảng tra cứu nhanh toàn bộ endpoint ở [Mục 6](#6-bảng-tra-cứu-nhanh-toàn-bộ-endpoint).

---

## 1. MÔI TRƯỜNG & ĐỊA CHỈ TRUY CẬP (ENVIRONMENT)

* **Base URL (HTTP)**: `http://localhost:5000`
* **Base URL (HTTPS)**: `https://localhost:7000`
* **Swagger UI (Giao diện test trực quan)**: `http://localhost:5000/swagger`
* **Android Emulator**: dùng `http://10.0.2.2:5000` thay cho `localhost`.
* **CORS**: Chỉ origin trong `Cors:AllowedOrigins` (appsettings) được gọi API. Chưa cấu hình + môi trường Development → cho phép `localhost` / `127.0.0.1` (mọi cổng) và IP mạng LAN (`192.168.x.x`, `10.x.x.x`, `172.16–31.x.x`). App mobile native không gửi `Origin` nên không bị ảnh hưởng.
* **Access token** sống **60 phút** (`JwtSettings:ExpireMinutes`). Hết hạn → API trả 401, client gọi `POST /api/auth/refresh` (refresh token sống 7 ngày). Lưu ý: `expiresAt` trong response đăng nhập là hạn của **refresh token**, không phải access token.
* **Rate limit** (vượt → **429**, body rỗng; giới hạn theo IP, riêng upload theo tài khoản nếu đã đăng nhập):

  | Endpoint | Giới hạn |
  |---|---|
  | `POST /api/incidents` (SOS) | 5 / phút |
  | `POST /api/auth/login` | 10 / phút |
  | `POST /api/auth/verify-email`, `POST /api/auth/reset-password` | 10 / phút (thêm: sai OTP 5 lần → mã bị hủy, phải xin mã mới) |
  | `POST /api/auth/register`, `forgot-password`, `resend-verification` | **5 / 10 phút** (dùng chung một bộ đếm) |
  | `POST /api/media/upload` | 30 / phút |
  | `POST /api/traffic/report` | 5 / phút (bộ đếm riêng, không ảnh hưởng SOS) |
* **URL ảnh / video** gửi trong `mediaUrls` (SOS) và `POST /api/ai/analyze` phải là URL do `POST /api/media/upload` trả về (Cloudinary của hệ thống). URL khác → 400.
* `POST /api/ai/analyze` chỉ dành cho **Operator, Admin**.

### Chuẩn định dạng Response chung (`ApiResponseDto<T>`)
Mọi API trả về đều tuân thủ cấu trúc JSON đồng nhất:
```json
{
  "success": true,
  "message": "Thông điệp phản hồi từ máy chủ",
  "data": { ... },
  "errors": null
}
```
* Khi thất bại (`success: false`), trường `message` chứa nguyên nhân và `errors` chứa danh sách chi tiết các lỗi kiểm tra dữ liệu (validation).
* Enum được trả về và nhận vào dưới dạng **chuỗi** (ví dụ `"Level2"`, `"Available"`), backend cũng chấp nhận số nguyên.

### Cơ chế Xác thực (Authentication)
* Sử dụng chuẩn **JWT Bearer Token**.
* Đối với các API yêu cầu đăng nhập, FE gửi header:
  ```http
  Authorization: Bearer <access_token>
  ```
* Với SignalR, truyền token qua query string: `?access_token=<JWT_TOKEN>`.

---

## 2. TÀI KHOẢN MẪU ĐỂ TEST (TEST ACCOUNTS)

Backend không seed dữ liệu mẫu. Khi khởi động, nếu DB chưa có thì chỉ tự tạo một tài khoản Admin để đăng nhập lần đầu; trạm, xe, tổ và các tài khoản Operator / RescueStaff / Citizen tạo qua giao diện Admin (hoặc Citizen tự đăng ký).

| Vai trò (Role) | Email | Mật khẩu | Ghi chú |
|---|---|---|---|
| **Admin** | `admin@gmail.com` | `12345678` | Tự tạo khi chưa có; không bị đặt lại mật khẩu nếu đã tồn tại. Nên đổi mật khẩu sau khi deploy |

---|---|---|---|
| **Admin (Mới)** | `admin@gmail.com` | `12345678` | Quản trị viên hệ thống (Đã cấu hình & kích hoạt) |
| **Admin** | `admin@emergencydispatch.com` | `Admin@123456` | Quản trị viên hệ thống, quản lý tài khoản/trạm |
| **Operator** | `operator@emergencydispatch.com` | `Operator@123456` | Điều phối viên (Xem hàng đợi, duyệt gợi ý AI) |
| **RescueStaff**| `staff@emergencydispatch.com` | `Staff@123456` | Đội cứu hộ (Nhận nhiệm vụ, cập nhật trạng thái) |
| **Citizen** | `citizen@emergencydispatch.com` | `Citizen@123456` | Người dân (Gửi SOS, theo dõi đội cứu hộ) |

---

## 3. DANH SÁCH CHI TIẾT CÁC API ĐÃ HOÀN THÀNH

### PHÂN HỆ 1: XÁC THỰC & TÀI KHOẢN (AUTH & USERS)

#### 1.1. Đăng nhập (`POST /api/auth/login`)
* **Mô tả**: Đăng nhập bằng Email và Mật khẩu, nhận cặp Access Token và Refresh Token.
* **Yêu cầu đăng nhập**: Không (Public)
* **Request Body**:
  ```json
  {
    "email": "admin@emergencydispatch.com",
    "password": "Admin@123456"
  }
  ```
* **Response (200 OK)**:
  ```json
  {
    "success": true,
    "message": "Đăng nhập thành công.",
    "data": {
      "accessToken": "eyJhbGciOiJIUzI1Ni...",
      "refreshToken": "by7pMrlYA5ze86...",
      "expiresAt": "2026-09-12T12:00:00Z",
      "user": {
        "id": "2d2b488a-1082-4806-9881-6e80dc6bfd3c",
        "fullName": "System Administrator",
        "email": "admin@emergencydispatch.com",
        "phoneNumber": "0901234567",
        "avatarUrl": null,
        "role": "Admin",
        "status": "Active",
        "stationId": null,
        "stationName": null
      }
    },
    "errors": null
  }
  ```

#### 1.2. Đăng ký tài khoản Người dân (`POST /api/auth/register`)
* **Mô tả**: Tạo tài khoản Citizen mới. Hệ thống tự động sinh mã OTP 6 số và gửi email xác nhận.
* **Yêu cầu đăng nhập**: Không (Public)
* **Request Body**:
  ```json
  {
    "fullName": "Nguyễn Văn A",
    "email": "nguyenvana@gmail.com",
    "password": "Password@123",
    "phoneNumber": "0912345678"
  }
  ```
* **Response (200 OK)**: Trả về Access Token + Refresh Token (Tài khoản được tạo với `isEmailVerified: false`).

#### 1.3. Xác thực Email bằng mã OTP (`POST /api/auth/verify-email`)
* **Mô tả**: Người dùng nhập mã OTP 6 số nhận được trong email để kích hoạt tài khoản. Hệ thống tự động gửi **Welcome Email** hướng dẫn cập nhật hồ sơ y tế cứu hộ khẩn cấp.
* **Request Body**:
  ```json
  {
    "email": "nguyenvana@gmail.com",
    "token": "123456"
  }
  ```

#### 1.4. Gửi lại mã xác thực Email (`POST /api/auth/resend-verification`)
* **Request Body**:
  ```json
  {
    "email": "nguyenvana@gmail.com"
  }
  ```

#### 1.5. Quên mật khẩu (`POST /api/auth/forgot-password`)
* **Mô tả**: Gửi mã OTP/Token đặt lại mật khẩu về hộp thư người dùng (hiệu lực 10 phút).
* **Request Body**:
  ```json
  {
    "email": "nguyenvana@gmail.com"
  }
  ```

#### 1.6. Đặt lại mật khẩu mới (`POST /api/auth/reset-password`)
* **Mô tả**: Đặt lại mật khẩu mới bằng mã OTP nhận từ email. Toàn bộ phiên đăng nhập cũ sẽ bị thu hồi.
* **Request Body**:
  ```json
  {
    "email": "nguyenvana@gmail.com",
    "token": "654321",
    "newPassword": "NewPassword@123",
    "confirmPassword": "NewPassword@123"
  }
  ```

#### 1.7. Đổi mật khẩu (`POST /api/auth/change-password`)
* **Header**: `Authorization: Bearer <token>`
* **Mô tả**: Đổi mật khẩu tài khoản đang đăng nhập. **Hệ thống tự động gửi Email cảnh báo bảo mật thời gian thực** kèm thời gian và địa chỉ IP thực hiện.
* **Request Body**:
  ```json
  {
    "currentPassword": "Password@123",
    "newPassword": "NewPassword@456"
  }
  ```

#### 1.8. Làm mới Token (`POST /api/auth/refresh`)
* **Mô tả**: Cấp Access Token mới khi Access Token cũ hết hạn mà không bắt người dùng đăng nhập lại.
* **Request Body**:
  ```json
  {
    "refreshToken": "by..."
  }
  ```

#### 1.9. Đăng xuất (`POST /api/auth/logout`)
* **Header**: `Authorization: Bearer <token>`
* **Mô tả**: Vô hiệu hóa Refresh Token trên database Neon.
* **Request Body**:
  ```json
  {
    "refreshToken": "by..."
  }
  ```

#### 1.10. Đăng nhập Google (`POST /api/auth/google`)
* **Mô tả**: Gửi Google ID Token lấy từ Google Sign-In, backend xác thực và trả về cặp JWT như đăng nhập thường.
* **Request Body**:
  ```json
  {
    "idToken": "eyJhbGciOiJSUzI1NiIs..."
  }
  ```

#### 1.11. Lấy thông tin cá nhân & Hồ sơ Y tế Khẩn cấp (`GET /api/users/me`)
* **Header**: `Authorization: Bearer <token>`
* **Response (200 OK)**:
  ```json
  {
    "success": true,
    "message": "Lấy thông tin cá nhân thành công.",
    "data": {
      "id": "70d2a8b9-2095-4fa5-9e16-6b51ec92703a",
      "fullName": "Lê Người Dân",
      "email": "citizen@emergencydispatch.com",
      "phoneNumber": "0904567890",
      "avatarUrl": null,
      "role": "Citizen",
      "status": "Active",
      "isEmailVerified": true,
      "dateOfBirth": "1995-05-15T00:00:00Z",
      "gender": 0,
      "citizenIdNumber": "079095012345",
      "address": "789 Điện Biên Phủ, Phường 22, Quận Bình Thạnh, TP. Hồ Chí Minh",
      "bloodType": 7,
      "medicalNotes": "Dị ứng thuốc kháng sinh nhóm Penicillin; Tiền sử huyết áp thấp.",
      "emergencyContactName": "Lê Thị Thân",
      "emergencyContactPhone": "0911223344",
      "emergencyContactRelationship": "Vợ",
      "fcmToken": null,
      "stationId": null,
      "stationName": null,
      "chronicConditions": [
        "Hen suyễn"
      ],
      "allergies": [
        "Penicillin"
      ],
      "currentMedications": [
        "Thuốc theo chỉ định"
      ],
      "mobilityLimitations": [
        "Sử dụng xe lăn"
      ],
      "preferredLanguage": "Tiếng Việt",
      "dependentsNote": "Có trẻ nhỏ và người cao tuổi sống cùng",
      "householdMembersCount": 4
    }
  }
  ```

#### 1.12. Cập nhật Hồ sơ Y tế Cứu hộ Khẩn cấp (`PUT /api/users/me`)
* **Header**: `Authorization: Bearer <token>`
* **Mô tả**: Cập nhật thông tin nhân thân, nhóm máu (1: A+, 2: A-, 3: B+, 4: B-, 5: AB+, 6: AB-, 7: O+, 8: O-), tiền sử bệnh án và người liên hệ khẩn cấp.
* **Request Body**:
  ```json
  {
    "fullName": "Lê Người Dân",
    "phoneNumber": "0904567890",
    "avatarUrl": "https://res.cloudinary.com/...",
    "dateOfBirth": "1995-05-15T00:00:00Z",
    "gender": 0,
    "citizenIdNumber": "079095012345",
    "address": "789 Điện Biên Phủ, Phường 22, Quận Bình Thạnh, TP. Hồ Chí Minh",
    "bloodType": 7,
    "medicalNotes": "Dị ứng thuốc kháng sinh nhóm Penicillin; Tiền sử huyết áp thấp.",
    "emergencyContactName": "Lê Thị Thân",
    "emergencyContactPhone": "0911223344",
    "emergencyContactRelationship": "Vợ",
    "chronicConditions": [
      "Hen suyễn"
    ],
    "allergies": [
      "Penicillin"
    ],
    "currentMedications": [
      "Thuốc theo chỉ định"
    ],
    "mobilityLimitations": [
      "Sử dụng xe lăn"
    ],
    "preferredLanguage": "Tiếng Việt",
    "dependentsNote": "Có trẻ nhỏ và người cao tuổi sống cùng",
    "householdMembersCount": 4
  }
  ```

* **Trường mở rộng** (GET trả về, PUT cập nhật):

  | Trường | Kiểu dữ liệu | Ý nghĩa / giới hạn |
  |---|---|---|
  | `chronicConditions` | `string[]` | Bệnh nền |
  | `allergies` | `string[]` | Dị ứng |
  | `currentMedications` | `string[]` | Thuốc đang sử dụng |
  | `mobilityLimitations` | `string[]` | Hạn chế thể chất / khuyết tật |
  | `preferredLanguage` | `string / null` | Ngôn ngữ ưu tiên, tối đa 50 ký tự |
  | `dependentsNote` | `string / null` | Người phụ thuộc, tối đa 1.000 ký tự |
  | `householdMembersCount` | `integer / null` | Số thành viên gia đình, từ 0 đến 100 |

* **Quy tắc cập nhật**:
  * `fullName` bắt buộc, tối đa 100 ký tự.
  * Bốn mảng Medical ID: bỏ trường hoặc gửi `null` thì giữ nguyên; gửi `[]` thì xóa danh sách.
  * `preferredLanguage`, `dependentsNote`, `householdMembersCount`: bỏ trường thì giữ nguyên; gửi `null` thì xóa.
  * Các quy tắc giữ nguyên trên chỉ áp dụng cho những trường được liệt kê. Với trường hồ sơ cũ như số điện thoại, ngày sinh, địa chỉ, nhóm máu, ghi chú y tế và ba trường `emergencyContact...`, bỏ trường trong PUT có thể xóa dữ liệu đang lưu; client cần gửi lại giá trị muốn giữ.

#### 1.13. Cập nhật FCM Token (`PUT /api/users/fcm-token`)
* **Header**: `Authorization: Bearer <token>`
* **Mô tả**: Đăng ký FCM Device Token để nhận Push Notification âm thanh còi hú khẩn cấp cho Mobile App.
* **Request Body**:
  ```json
  {
    "fcmToken": "f7dK9L2xP0w:APA91bH..."
  }
  ```

#### 1.14. Một người liên hệ khẩn cấp
* Hồ sơ chỉ lưu một người liên hệ qua `emergencyContactName`, `emergencyContactPhone`, `emergencyContactRelationship`.
* Đọc/cập nhật bằng `GET/PUT /api/users/me`, dùng JWT của tài khoản. PUT vẫn cần `fullName` và các giá trị hồ sơ muốn giữ.
* Không có API quản lý danh sách nhiều người thân hoặc cấu hình gửi tin nhắn tự động.

---

### PHÂN HỆ 2: BÁO CÁO SỰ CỐ KHẨN CẤP & ĐIỀU PHỐI (INCIDENTS & CAD QUEUE)

#### 2.1. Gửi báo cáo sự cố SOS (`POST /api/incidents` hoặc `POST /api/incidents/sos`)
* **Mô tả**: Tạo sự cố mới. Hỗ trợ **người dân chưa đăng nhập (khách vãng lai)** hoặc **đã đăng nhập** (gửi kèm token để tự điền tên/SĐT).
  * API trả về **ngay lập tức** với trạng thái `AiProcessing` (nếu có ảnh) hoặc `Pending` (không có ảnh). AI chạy nền và kết quả được đẩy realtime qua SignalR (`ReceiveIncidentUpdate`).
  * AI gán nhãn nguy cơ (`hazardTags`) và xếp mức độ nguy cấp (`severity` từ `Level1` đến `Level3`).
  * Nếu AI lỗi mạng/timeout, hệ thống tự động Fallback về mức độ `Unclassified` (Mức 0) và đẩy lên đầu hàng đợi của Operator để xem xét thủ công.
* **Request Body**:
  ```json
  {
    "title": "Hỏa hoạn khu dân cư",
    "description": "Thấy khói đen bốc lên nghi ngút từ tầng 2, nghi có người mắc kẹt bên trong",
    "latitude": 10.776889,
    "longitude": 106.700806,
    "locationAddress": "123 Lê Lợi, P. Bến Thành, Quận 1, TP.HCM",
    "reporterName": "Trần Văn Dân",
    "reporterPhone": "0909123456",
    "mediaUrls": [
      "https://images.unsplash.com/photo-1542382257-80dedb725088?w=800"
    ]
  }
  ```
* **Response (200 OK)**:
  ```json
  {
    "success": true,
    "message": "Đã tiếp nhận SOS. AI đang phân tích mức độ nguy hiểm, kết quả sẽ được cập nhật realtime.",
    "data": {
      "id": "f8a7e584-3c6d-4b82-9f12-9c3f0b2a7d4e",
      "title": "Hỏa hoạn khu dân cư",
      "description": "Thấy khói đen bốc lên nghi ngút...",
      "latitude": 10.776889,
      "longitude": 106.700806,
      "locationAddress": "123 Lê Lợi, P. Bến Thành, Quận 1, TP.HCM",
      "status": "AiProcessing",
      "severity": "Unclassified",
      "reporterName": "Trần Văn Dân",
      "reporterPhone": "0909123456",
      "createdAt": "2026-09-05T14:30:00Z",
      "mediaItems": [
        {
          "id": "...",
          "mediaUrl": "https://images.unsplash.com/...",
          "mediaType": "Photo"
        }
      ],
      "aiClassification": null,
      "reportedByUserId": null,
      "guestCancellationToken": "<mã hủy Guest do BE sinh khi tạo sự cố>"
    }
  }
  ```
* **Sau khi AI xong** (`GET /api/incidents/{id}` hoặc sự kiện SignalR), trường `aiClassification` có dạng:
  ```json
  {
    "hazardTags": ["fire", "heavy_smoke", "residential_area"],
    "severityScore": 3,
    "summary": "Phát hiện đám cháy bùng phát tại khu vực nhà ở kèm khói đặc, nguy cơ cháy lan cao.",
    "confidenceScore": 0.92,
    "modelName": "Qwen2.5-VL-3B-LoRA (Local GPU)",
    "isSuccess": true,
    "processingDurationMs": 1420,
    "isTrafficJam": false,
    "trafficJamStatus": "Suspected",
    "trafficJamEvidence": "Cả YOLO (15 xe [car: 6, motorcycle: 9]) và Qwen đều nhận định có ùn tắc giao thông.",
    "jamVehicleCount": 15,
    "jamCountsByType": {
      "car": 6,
      "motorcycle": 9,
      "bus": 0,
      "truck": 0
    },
    "trafficJamVerifiedByUserId": null,
    "trafficJamVerifiedAt": null
  }
  ```

* **Mã hủy Guest SOS**:
  * Khi tạo SOS chưa đăng nhập, response có `data.guestCancellationToken` tương ứng `data.id`, hiệu lực **24 giờ**.
  * Mã là bí mật, không phải JWT. Theo quy tắc main hiện tại, endpoint hủy bắt buộc đăng nhập; mã này chưa cấp quyền tự hủy cho Guest.
  * Chỉ trả mã trong response tạo Guest SOS; không trả qua GET chi tiết, danh sách, hàng đợi hoặc sự kiện realtime. SOS tạo khi đã đăng nhập không có mã này.
  * Guest SOS cần Operator/Admin hỗ trợ hủy; không có API lấy lại mã.
  * Token dùng ASP.NET Core Data Protection; khi triển khai cần giữ key ring qua các lần khởi động và chia sẻ key ring giữa các API instance để xác minh token trong thời hạn.
* **Hồ sơ trong response**: SOS gắn tài khoản khi tìm được hồ sơ có `reporterMedicalProfile` gồm Medical ID, Special Info và ba trường `emergencyContactName`, `emergencyContactPhone`, `emergencyContactRelationship`. Guest không có hồ sơ tài khoản liên kết. Số liên hệ khẩn cấp được che theo cùng quy tắc bảo vệ số điện thoại của response.

#### 2.2. Hàng đợi sự cố chờ duyệt dành cho Điều phối viên (`GET /api/incidents/queue`)
* **Mô tả**: Lấy danh sách sự cố chưa duyệt (`Pending`, `AiProcessing` hoặc `AiProcessed`).
* **Thuật toán ưu tiên hiển thị (Priority Ordering)**:
  1. Các sự cố **`Unclassified` (Mức 0 - do AI không phân loại được hoặc gặp lỗi)** luôn được đẩy **lên đầu trang** để Operator thẩm tra thủ công khẩn cấp.
  2. Tiếp theo là các sự cố nguy hiểm giảm dần: **Mức 3 $\rightarrow$ Mức 2 $\rightarrow$ Mức 1**.
  3. Cùng mức độ thì ưu tiên sự cố gửi trước (FIFO).
* **Response (200 OK)**: Danh sách mảng các sự cố kèm đầy đủ ảnh và phân tích AI.

#### 2.3. Lấy chi tiết sự cố (`GET /api/incidents/{id}`)
* **Mô tả**: Xem thông tin chi tiết một sự cố theo GUID.

#### 2.4. Danh sách sự cố có phân trang & bộ lọc (`GET /api/incidents`)
* **Query Parameters**:
  * `pageIndex`: Số trang (mặc định: 1)
  * `pageSize`: Số phần tử/trang (mặc định: 10, tối đa: 50)
  * `status`: Lọc theo trạng thái (`Pending`, `AiProcessed`, `Verified`, `Dispatched`, ...)
  * `severity`: Lọc theo mức độ (`Unclassified`, `Level1`, `Level2`, `Level3`)
  * `searchTerm`: Tìm kiếm theo từ khóa trong tiêu đề, mô tả, địa chỉ
  * `fromDate`, `toDate`: Lọc theo khoảng thời gian tạo
* **Response (200 OK)**:
  ```json
  {
    "success": true,
    "data": {
      "items": [ ... ],
      "pageIndex": 1,
      "pageSize": 10,
      "totalCount": 42,
      "totalPages": 5,
      "hasPreviousPage": false,
      "hasNextPage": true
    }
  }
  ```

#### 2.5. Điều phối viên xác minh sự cố (`PUT /api/incidents/{id}/verify`)
* **Mô tả**: Cơ chế **Human-in-the-loop**: Operator xác nhận hoặc ghi đè (override) mức độ nghiêm trọng mà AI đã gợi ý trước khi phát lệnh điều phối xe cứu hộ. Hỗ trợ xác nhận/bác bỏ trạng thái ùn tắc giao thông cùng lúc.
* **Header**: `Authorization: Bearer <token_cua_operator>`
* **Request Body** (`confirmedSeverity`: `Level1` / `Level2` / `Level3`, `confirmedTrafficJamStatus` tùy chọn: `Confirmed` (3) hoặc `Dismissed` (4)):
  ```json
  {
    "confirmedSeverity": "Level3",
    "adjustedTitle": "Cháy lớn tại số 123 Lê Lợi, Quận 1 (Đã xác minh)",
    "operatorNotes": "Đã liên hệ người dân qua SĐT 0909123456 xác nhận có 2 người bị kẹt tầng 2.",
    "confirmedTrafficJamStatus": "Confirmed"
  }
  ```
* **Response (200 OK)**: Sự cố chuyển sang trạng thái `Verified`.

#### 2.6. Thẩm định trạng thái ùn tắc giao thông độc lập (`PUT /api/incidents/{id}/traffic-jam-status`)
* **Mô tả**: Cơ chế **Human-in-the-loop** chuyên biệt cho giao thông: Operator hoặc Admin thẩm định cảnh báo ùn tắc giao thông do AI gợi ý (hoặc điều chỉnh lại nhận định), chuyển trạng thái sang `Confirmed` (Xác nhận kẹt xe) hoặc `Dismissed` (Bác bỏ / đường thông thoáng).
* **Header**: `Authorization: Bearer <token_cua_operator>`
* **Request Body**:
  ```json
  {
    "status": "Confirmed",
    "notes": "Quan sát camera ngã tư thấy các phương tiện đang kẹt cứng kéo dài"
  }
  ```
  *(Chấp nhận `status`: `"Confirmed"` (3) hoặc `"Dismissed"` (4))*
* **Response (200 OK)**: Trả về chi tiết sự cố với `aiClassification.trafficJamStatus` cập nhật, `aiClassification.isTrafficJam = true` (nếu Confirmed) và thông tin `trafficJamVerifiedByUserId`, `trafficJamVerifiedAt`.
* **Cơ chế chống ghi đè khi AI hoàn thành trễ (Late AI Protection)**: Nếu Operator đã thẩm định trạng thái ùn tắc trước khi AI pipeline chạy xong, kết quả AI trả về sau sẽ **không ghi đè** trạng thái do người điều phối đã chốt.

#### 2.7. Hủy sự cố báo sai / báo khống (`PUT /api/incidents/{id}/cancel`)
* **Quyền hạn theo main hiện tại (BR-08)**: bắt buộc JWT, chỉ nhận vai trò Citizen, Operator hoặc Admin.
  * Citizen chỉ tự hủy SOS của mình trước khi có xe được điều động. Chặn tự hủy khi trạng thái là `Dispatched`/`InProgress` hoặc có phân công đang hoạt động.
  * Operator/Admin được hủy theo quyền điều phối, nhưng không được thao tác khi Operator khác đang giữ khóa mềm còn hiệu lực.
  * Guest chưa đăng nhập không được gọi endpoint này, kể cả có `guestCancellationToken`; cần Operator/Admin hỗ trợ.
* **Request Body**:
  ```json
  {
    "reason": "Đã xác minh báo nhầm sự cố"
  }
  ```
* `reason` không bắt buộc, tối đa 500 ký tự; bỏ trống dùng lý do mặc định theo ngôn ngữ request. Trường `cancellationToken` vẫn còn trong DTO để tương thích nhưng không cấp quyền hủy Guest trong luồng hiện tại.
* **200 OK**: `success:true`, `data.status: "Cancelled"`. Operator/Admin có thể thu hồi các phân công đang hoạt động theo logic xử lý và phát cập nhật realtime.
* **400 Bad Request**: không tìm thấy sự cố; đã `Completed`/`Cancelled`; người dân không sở hữu sự cố hoặc đội cứu hộ đã được điều động.
* **401 Unauthorized**: chưa đăng nhập; **403 Forbidden**: JWT không có vai trò được phép; **409 Conflict**: Operator/Admin bị chặn do khóa mềm của Operator khác, `errorCode: "CONFLICT"`.

---

### PHÂN HỆ 3: TẢI LÊN HÌNH ẢNH / VIDEO (MEDIA UPLOAD)

#### 3.1. Upload tệp tin lên Cloudinary (`POST /api/media/upload`)
* **Mô tả**: Tải ảnh/video hoặc audio hiện trường. Ảnh/video giữ contract cũ; audio riêng tư trả `uploadToken`, xem phần Audio Evidence cuối tài liệu.
* **Content-Type**: `multipart/form-data`
* **Form Field**: `file` (tệp tin binary)
* **Quy tắc kiểm tra (Validation Rule)**:
  * **Hình ảnh**: Tối đa **10 MB** (Định dạng: `image/jpeg`, `image/png`, `image/webp`).
  * **Video**: Tối đa **30 MB** (Định dạng: `video/mp4`, `video/quicktime`).
* **Response (200 OK)**:
  ```json
  {
    "success": true,
    "message": "Tải tệp tin lên thành công.",
    "data": {
      "url": "https://res.cloudinary.com/dignpno2i/image/upload/v1725540000/emergency_dispatch/images/sample.jpg",
      "publicId": "emergency_dispatch/images/sample",
      "mediaType": "Photo",
      "fileSizeBytes": 2048500,
      "mimeType": "image/jpeg"
    }
  }
  ```

---

### PHÂN HỆ 4: KIỂM THỬ ĐỘC LẬP MÔ HÌNH AI (AI DIRECT EVALUATION)

#### 4.1. Phân tích ảnh bằng AI (`POST /api/ai/analyze`)
* **Mô tả**: Phục vụ trang giới thiệu công nghệ (Demo Showcase) hoặc kiểm thử độc lập mà không cần tạo bản ghi sự cố.
* **Request Body**:
  ```json
  {
    "mediaUrl": "https://images.unsplash.com/photo-1542382257-80dedb725088?w=800",
    "additionalContext": "Khu vực dân cư đông đúc, gần trạm xăng"
  }
  ```
* **Response (200 OK)**:
  ```json
  {
    "success": true,
    "message": "Phân tích hiện trường bằng AI hoàn tất thành công.",
    "data": {
      "hazardTags": ["fire", "gas_station_nearby", "high_risk"],
      "severityScore": 3,
      "summary": "Phát hiện đám cháy lan rộng gần trạm xăng dầu, nguy cơ cháy nổ cực kỳ nguy hiểm.",
      "confidenceScore": 0.96,
      "modelName": "qwen/qwen3-vl-32b-instruct",
      "isSuccess": true,
      "processingDurationMs": 380
    }
  }
  ```

---

### PHÂN HỆ 5: ĐIỀU PHỐI CỨU HỘ THÔNG MINH (DISPATCH & RECOMMENDER ENGINE)

#### 5.1. Gợi ý đội cứu hộ tối ưu (`GET /api/dispatch/recommend`)
* **Endpoint**: `GET /api/dispatch/recommend?incidentId={id}&algorithm=NearestAvailable&maxDistanceKm=15`
* **Quyền hạn**: `Operator`, `Admin`
* **Query Parameters**:
  * `incidentId` (bắt buộc): ID sự cố cần điều phối.
  * `algorithm` (tùy chọn): `NearestAvailable` (mặc định — gần nhất theo Haversine) hoặc `LoadAware` (cân bằng tải theo số nhiệm vụ đang xử lý).
  * `unitType` (tùy chọn): Lọc loại xe (`Ambulance`, `FireTruck`, `LadderTruck`, `RescueBoat`, `HeavyRescueVehicle`, `PolicePatrol`). Bỏ trống thì hệ thống tự suy luận theo loại sự cố.
  * `maxDistanceKm` (tùy chọn, mặc định 15): Bán kính tìm kiếm.
* **Response**: `200 OK`
```json
{
  "success": true,
  "message": "Lấy danh sách gợi ý thành công",
  "data": [
    {
      "rescueUnitId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "plateNumber": "51A-115.01",
      "unitType": "Ambulance",
      "status": "Available",
      "stationId": "a1b2c3d4-...",
      "stationName": "Trạm Cứu hộ Trung tâm Quận 1",
      "currentLat": 10.7769,
      "currentLng": 106.7009,
      "distanceKm": 1.45,
      "estimatedEtaMinutes": 4.5,
      "activeTasksCount": 0,
      "score": 40.82,
      "algorithmUsed": "NearestAvailable",
      "recommendationReason": "Khoảng cách: 1.45 km (4 phút). Trạng thái: Available."
    }
  ]
}
```

#### 5.2. Danh sách xe khả dụng quanh sự cố (`GET /api/dispatch/available-units`)
* **Endpoint**: `GET /api/dispatch/available-units?incidentId={id}&maxDistanceKm=15`
* **Quyền hạn**: `Operator`, `Admin`
* **Mô tả**: Trả về các xe khả dụng trong bán kính, sắp xếp theo khoảng cách (cùng định dạng với 5.1).

#### 5.3. Điều phối xe cứu hộ tới sự cố (`POST /api/dispatch/assign`)
* **Endpoint**: `POST /api/dispatch/assign`
* **Quyền hạn**: `Operator`, `Admin`
* **Mô tả**: Gán **một** xe cứu hộ cho sự cố (gọi nhiều lần nếu cần nhiều xe). Hệ thống chuyển sự cố sang `Dispatched`, xe sang `Dispatched`, ghi Audit Trail và phát sự kiện SignalR `ReceiveJobAssigned` tới Operator + đội cứu hộ của trạm.
* **Body Request**:
```json
{
  "incidentId": "d3b07384-d113-40e1-bbbb-b9961a9ee001",
  "rescueUnitId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "notes": "Ưu tiên cấp cứu nạn nhân bỏng tầng 2, tiếp cận từ cổng Đông."
}
```
* **Response**: `200 OK` — trả về chi tiết lượt phân công (`DispatchAssignment`) với `status: "Dispatched"`.

#### 5.4. Chi tiết phân công (`GET /api/dispatch/assignments/{id}`)
* **Quyền hạn**: Đã đăng nhập.

#### 5.5. Danh sách phân công của một sự cố (`GET /api/dispatch/assignments/incident/{incidentId}`)
* **Quyền hạn**: Công khai.

#### 5.6. Nhiệm vụ của Đội cứu hộ (`GET /api/dispatch/my-assignments`)
* **Quyền hạn**: `RescueStaff`, `Operator`, `Admin`
* **Mô tả**: Dành cho App Mobile / Web Staff. Trả về toàn bộ nhiệm vụ của các xe thuộc **trạm** của nhân viên đang đăng nhập (mới nhất trước). Tài khoản chưa gán trạm sẽ nhận danh sách rỗng.

#### 5.7. Cập nhật trạng thái nhiệm vụ (`PUT /api/dispatch/assignments/{id}/status`)
* **Quyền hạn**: `RescueStaff`, `Operator`, `Admin`
* **Mô tả**: Đội cứu hộ cập nhật tiến trình theo vòng đời:
  * `Accepted`: Đã nhận lệnh.
  * `EnRoute`: Đang trên đường tới hiện trường.
  * `OnScene`: Đã có mặt tại hiện trường.
  * `Cancelled`: Lệnh điều phối bị hủy.
  * (Hoàn tất nhiệm vụ dùng API 5.8.)
* **Body Request**:
```json
{
  "status": "OnScene",
  "notes": "Đã tiếp cận hiện trường, đang triển khai đội hình sơ cứu."
}
```
* **Response**: `200 OK` — phát SignalR `ReceiveAssignmentStatus`.

#### 5.8. Nghiệm thu & đóng nhiệm vụ (`POST /api/dispatch/assignments/{id}/resolve`)
* **Quyền hạn**: `RescueStaff`, `Operator`, `Admin`
* **Mô tả**: Đánh dấu phân công `Completed`, trả xe về `Available`, **đóng hồ sơ sự cố** (`Completed`) và ghi nhận thời gian xử lý (Telemetry RQ3).
* **Body Request** (`resolutionSummary` tối thiểu 10 ký tự):
```json
{
  "resolutionSummary": "Đã dập tắt đám cháy hoàn toàn lúc 14:45. 2 nạn nhân đã được đưa vào Bệnh viện Quận 1 an toàn.",
  "evidenceMediaUrls": ["https://res.cloudinary.com/.../after.jpg"],
  "handoverNotes": "Bàn giao hiện trường cho công an phường."
}
```
* **Response**: `200 OK`

#### 5.9. Theo dõi đường di chuyển xe cứu hộ cho Người dân (`GET /api/dispatch/tracking/incident/{incidentId}`)
* **Quyền hạn**: Công khai (người báo vãng lai cũng xem được bằng `incidentId`).
* **Mô tả**: Trả về vị trí xe hiện tại, **lộ trình di chuyển** (`routeTrajectory` — danh sách điểm tọa độ để vẽ polyline trên bản đồ), khoảng cách, ETA và các mốc thời gian. Nếu chưa có xe được phân công, `dispatchStatus = "PendingDispatch"`.
* **Gợi ý tích hợp**: Gọi API này để vẽ lộ trình ban đầu, sau đó kết nối `/hubs/tracking`, gọi `SubscribeIncident(incidentId)` và lắng nghe `ReceiveRescueUnitLocation` để di chuyển marker xe realtime.
* **Response**: `200 OK`
```json
{
  "success": true,
  "message": "Lấy thông tin lộ trình di chuyển cứu hộ thành công.",
  "data": {
    "incidentId": "d3b07384-...",
    "incidentTitle": "Hỏa hoạn khu dân cư",
    "incidentAddress": "123 Lê Lợi, Quận 1",
    "incidentLat": 10.776889,
    "incidentLng": 106.700806,
    "incidentStatus": "Dispatched",
    "incidentSeverity": "Level3",
    "rescueUnitId": "3fa85f64-...",
    "plateNumber": "51A-115.01",
    "unitTypeName": "FireTruck",
    "stationName": "Trạm Cứu hộ Trung tâm Quận 1",
    "stationPhoneNumber": "02838123456",
    "vehicleLat": 10.7812,
    "vehicleLng": 106.6951,
    "lastLocationUpdateAt": "2026-10-18T14:32:10Z",
    "routeTrajectory": [
      { "latitude": 10.7812, "longitude": 106.6951 },
      { "latitude": 10.7798, "longitude": 106.6972 },
      { "latitude": 10.776889, "longitude": 106.700806 }
    ],
    "distanceKm": 0.85,
    "estimatedArrivalMinutes": 3,
    "dispatchStatus": "EnRoute",
    "dispatchedAt": "2026-10-18T14:30:00Z",
    "acceptedAt": "2026-10-18T14:30:40Z",
    "arrivedAt": null,
    "completedAt": null,
    "notes": null
  }
}
```

---

### PHÂN HỆ 6: CẢNH BÁO ĐIỂM NÓNG GIAO THÔNG (TRAFFIC HOTSPOTS)

#### 6.1. Báo cáo điểm nghẽn giao thông (`POST /api/traffic/report`)
* **Quyền hạn**: Công khai (gửi kèm token nếu đã đăng nhập).
* **Mô tả**: Cảnh báo điểm kẹt xe, tai nạn hoặc ngập lụt cản trở xe cứu hộ. Điểm nóng tự động hết hạn sau `ttlMinutes` (10–180 phút, mặc định 45) và được worker `HotspotCleanupWorker` dọn dẹp ngầm. Phát SignalR `ReceiveTrafficHotspot`.
* **Body Request** (`congestionLevel`: `Low`, `Moderate`, `Severe`, `Blocked`):
```json
{
  "title": "Ùn tắc nghiêm trọng tại ngã tư D1 - D2",
  "description": "Va chạm giữa 2 xe tải gây chắn toàn bộ làn đường hướng vào Lô E",
  "latitude": 10.8415,
  "longitude": 106.8105,
  "locationAddress": "Ngã tư D1 - D2, Khu Công nghệ cao",
  "congestionLevel": "Severe",
  "mediaUrl": null,
  "reporterName": "Nguyễn Văn B",
  "reporterPhone": "0909000111",
  "ttlMinutes": 60
}
```
* **Response**: `200 OK` (Trả về chi tiết Hotspot và thời gian hết hạn `expiresAt`).

* Điểm nghẽn mới được gán **trạm phụ trách** là trạm gần nhất (`responsibleStationId`, giống cách giao sự cố).

**Vòng đời** (`status`, luồng phụ không chia cấp độ):
```
Active ──(assign)──► Assigned ──(resolve)──► Resolved
  │                     │
  ├──(hết TTL)──► Expired └──(unassign)──► Active
  └──(resolve)──► Resolved
```
* `Assigned` **không tự hết hạn** (worker chỉ chuyển `Active` quá TTL sang `Expired`); `remainingMinutes = 0`.
* Trường mới trong `TrafficHotspotResponseDto`: `status`, `responsibleStationId`, `responsibleStationName`, `assignedRescueUnitId`, `assignedUnitPlate`, `assignedUnitStationId`, `assignedAt`, `resolvedAt`, `resolutionNote`, `sourceIncidentId`. `isActive = true` khi `Active` (chưa hết hạn) hoặc `Assigned`.

#### 6.2. Danh sách điểm nghẽn đang hoạt động (`GET /api/traffic/active`)
* **Quyền hạn**: Công khai (Web CAD và App Mobile).
* **Mô tả**: Trả về các điểm nghẽn còn trên bản đồ: `Active` chưa hết hạn và `Assigned` (kèm biển số xe đang xử lý).

#### 6.3. Giải tỏa điểm nghẽn (`PUT /api/traffic/{id}/resolve`)
* **Quyền hạn**: `Operator`, `Admin`, `RescueStaff`
* **Body (tùy chọn)**: `{ "note": "Đã phân luồng xong" }` (tối đa 500 ký tự). Gọi không body vẫn hợp lệ.
* Điểm nghẽn `Active`: như cũ, mọi vai trò trên đều giải tỏa được (Operator chỉ trạm phụ trách).
* Điểm nghẽn `Assigned`: chỉ Operator trạm phụ trách / Admin, hoặc **RescueStaff thuộc trạm của xe được giao**; khác → `403`. Xe được giao trở về `Available`.
* Phát `ReceiveTrafficHotspot` và (nếu có đội) `ReceiveTrafficTaskAssigned` với `action = "Resolved"`. Ghi audit `TrafficResolved`.

#### 6.4. Chi tiết điểm nghẽn (`GET /api/traffic/{id}`)
* **Quyền hạn**: `Operator`, `Admin`, `RescueStaff`. Trả cả điểm nghẽn đã giải tỏa / hết hạn. Không có → `404`.

#### 6.5. Giao xe / đội giải tỏa điểm nghẽn (`PUT /api/traffic/{id}/assign`)
* **Quyền hạn**: `Operator` (điểm nghẽn và xe phải thuộc trạm mình), `Admin` (mọi trạm).
* **Body**: `{ "rescueUnitId": "guid", "notes": "Phân luồng xe container cổng D1" }` (`notes` tùy chọn). Chấp nhận mọi loại xe (gợi ý dùng `PolicePatrol`).
* **Điều kiện**: điểm nghẽn `Active` và chưa hết hạn; xe `Available`, không có lượt điều phối sự cố đang chạy, không đang xử lý điểm nghẽn khác.
* **Kết quả**: điểm nghẽn → `Assigned`; xe → `Dispatched` (không được gợi ý cho sự cố tới khi giải tỏa / bị rút). Phát `ReceiveTrafficHotspot`, `ReceiveTrafficTaskAssigned` (`action = "Assigned"`, gửi nhân viên trạm của xe + trung tâm điều phối), `ReceiveRescueUnitStatus`; push notification loại `TrafficTask` tới nhân viên trạm của xe; ghi audit `TrafficTaskAssigned`.
* **Lỗi**: `404` không thấy điểm nghẽn / xe · `403` khác trạm · `409` điểm nghẽn đã có xe, xe không sẵn sàng, hoặc bị người khác cập nhật cùng lúc · `400` điểm nghẽn đã giải tỏa / hết hạn.

#### 6.6. Rút xe khỏi điểm nghẽn (`PUT /api/traffic/{id}/unassign`)
* **Quyền hạn**: `Operator` trạm phụ trách, `Admin`.
* **Body**: `{ "reason": "Cần xe cho sự cố cháy" }` (bắt buộc ≥ 5 ký tự). Dùng khi cần xe cho sự cố khẩn cấp (sự cố được ưu tiên hơn điểm nghẽn).
* **Kết quả**: xe → `Available`; điểm nghẽn → `Active` (nếu đã quá TTL sẽ bị worker chuyển `Expired` ở lần quét kế tiếp). Phát `ReceiveTrafficTaskAssigned` (`action = "Unassigned"`), push `TrafficTask`, audit `TrafficTaskUnassigned`.

#### 6.7. Sự kiện realtime `ReceiveTrafficTaskAssigned` (Hub `/hubs/incidents`)
```json
{ "action": "Assigned | Unassigned | Resolved", "rescueUnitId": "guid", "plateNumber": "51B-003.14",
  "unitStationId": "guid", "notes": "…", "hotspot": { /* TrafficHotspotResponseDto */ }, "changedAt": "…" }
```

---

### PHÂN HỆ 7: CẤU HÌNH LEO THANG SỰ CỐ TỰ ĐỘNG (ESCALATION RULE ENGINE)

#### 7.1. Lấy danh sách quy tắc leo thang (`GET /api/escalation/rules`)
* **Quyền hạn**: `Admin`, `Operator`
* Xem chi tiết một quy tắc: `GET /api/escalation/rules/{id}`.

#### 7.2. Tạo mới quy tắc leo thang (`POST /api/escalation/rules`)
* **Quyền hạn**: `Admin`
* **Mô tả**: Thiết lập quy tắc cho background worker `EscalationWorker`. Khi có sự cố mức độ nghiêm trọng `>= minSeverityLevel` không được tiếp nhận sau `timeoutMinutes` (1–60), hệ thống tự động đổi trạng thái sự cố sang `Escalated` và phát cảnh báo `ReceiveEscalationAlert` tới các vai trò trong `notifyRoles`.
* **Body Request**:
```json
{
  "description": "Leo thang khẩn cấp sự cố Cấp 3 chưa duyệt quá 5 phút",
  "minSeverityLevel": "Level3",
  "timeoutMinutes": 5,
  "notifyRoles": "[\"Admin\",\"Operator\"]",
  "expandRadiusPercent": 50,
  "isActive": true
}
```
* **Response**: `200 OK`

#### 7.3. Cập nhật quy tắc (`PUT /api/escalation/rules/{id}`)
* **Quyền hạn**: `Admin`
* **Body Request**: Tương tự `POST`, có thể đặt `isActive: false` để vô hiệu hóa quy tắc tức thời.

#### 7.4. Xóa mềm quy tắc (`DELETE /api/escalation/rules/{id}`)
* **Quyền hạn**: `Admin`

#### 7.5. Lịch sử kích hoạt leo thang (`GET /api/escalation/logs`)
* **Endpoint**: `GET /api/escalation/logs?incidentId={id}&page=1&pageSize=50`
* **Quyền hạn**: `Admin`, `Operator`
* `incidentId` tùy chọn — bỏ trống để xem toàn bộ.

#### 7.6. Chạy kiểm tra leo thang thủ công (`POST /api/escalation/trigger-check`)
* **Quyền hạn**: `Admin`
* **Mô tả**: Kích hoạt ngay một lượt quét (phục vụ demo/kiểm thử, không cần chờ chu kỳ worker).

---

### PHÂN HỆ 8: ĐA NGÔN NGỮ (BILINGUAL LOCALIZATION `vi` / `en`)

#### 8.1. Kiểm tra ngôn ngữ hiện tại của Client (`GET /api/localization/info`)
* **Quyền hạn**: Công khai
* **Cơ chế xác định ngôn ngữ của Backend**:
  1. Header HTTP: `Accept-Language: en` (hoặc `vi`)
  2. Query string: `?culture=en` (hoặc `?culture=vi`)
  3. Mặc định: Tự động fallback về Tiếng Việt (`vi`).
* **Response**: `200 OK`
```json
{
  "success": true,
  "message": "Current culture information retrieved successfully",
  "data": {
    "currentCulture": "en",
    "supportedCultures": [
      { "code": "vi", "name": "Tiếng Việt (Vietnamese)" },
      { "code": "en", "name": "English (US)" }
    ]
  }
}
```

---

#### 8.2. Song ngữ cho Medical ID, Special Info và hủy SOS
* Gửi `Accept-Language: vi` hoặc `Accept-Language: en`; cũng hỗ trợ `vi-VN`, `en-US`. Mặc định là tiếng Việt. Header được ưu tiên trước query `?culture=`.
* Dùng cùng `ILocalizationService` / `LocalizationHelper` và `LocalizationCatalog` của dự án. Không cần endpoint riêng cho từng ngôn ngữ.
* Thông báo thành công/thất bại của hồ sơ, tạo SOS và hủy SOS dùng ngôn ngữ request; thông báo động có ID hoặc số xe cũng được dịch theo mẫu.
* Lỗi DataAnnotations của các DTO hồ sơ/hủy SOS được dịch trong `ValidationProblemDetails.errors`; giữ nguyên HTTP 400, tên field và cấu trúc lỗi mặc định. Lỗi FluentValidation của tạo SOS nằm trong `ApiResponseDto.errors`.
* Tên field JSON, ID, enum như `Cancelled`, `Level3` giữ nguyên ở cả hai ngôn ngữ. Nội dung người dùng nhập như bệnh nền, dị ứng, ngôn ngữ ưu tiên, ghi chú và quan hệ không tự dịch.
* `preferredLanguage` là dữ liệu hồ sơ, không thay thế `Accept-Language` để chọn ngôn ngữ API.
* Lý do hủy mặc định và ghi chú hệ thống khi hủy được tạo theo ngôn ngữ request, lưu nguyên văn; đổi header khi xem lại không dịch lại nội dung đã lưu.
* Test Swagger: chạy lại cùng request với header `vi` và `en`; kiểm tra `message`/lỗi validation thay đổi ngôn ngữ, trong khi giá trị hồ sơ và tên field giữ nguyên. Với test hủy SOS, dùng Citizen sở hữu sự cố hoặc Operator/Admin và tạo hai sự cố riêng cho hai ngôn ngữ; Guest chưa đăng nhập phải nhận 401.

### PHÂN HỆ 9: KẾT NỐI REAL-TIME WEBSOCKET (SIGNALR HUBS)

Backend cung cấp 2 SignalR Hubs. Khi kết nối có token, server **tự động thêm kết nối vào nhóm theo vai trò**:
* `Operator`, `Admin` → nhóm `operators` (Admin thêm nhóm `admins`).
* `RescueStaff` → nhóm `rescuers` và nhóm trạm `station:{stationId}`.
* Người báo (kể cả khách không token) gọi `SubscribeIncident(incidentId)` để vào nhóm `incident:{incidentId}`.

#### 9.1. Incident Hub — Sự cố & điều phối (`/hubs/incidents`)
* **URL**: `http://localhost:5000/hubs/incidents?access_token=<JWT_TOKEN>`
* **Client gọi lên Server (Invoke)**:
  * `SubscribeIncident(incidentId)` / `UnsubscribeIncident(incidentId)`
* **Client lắng nghe từ Server (On)**:

| Sự kiện | Người nhận | Payload |
|---|---|---|
| `ReceiveNewIncident` | `operators` | Sự cố SOS mới (`IncidentResponseDto`) |
| `ReceiveIncidentUpdate` | `operators` | Sự cố cập nhật đầy đủ (sau khi AI xong, xác minh, điều phối, đóng) |
| `ReceiveIncidentStatus` | `incident:{id}` | Trạng thái rút gọn cho người báo (không kèm dữ liệu y tế) |
| `ReceiveJobAssigned` | `rescuers`, `station:{id}`, `operators` | Lệnh phân công mới (`DispatchAssignmentResponseDto`) |
| `ReceiveAssignmentStatus` | `operators`, `incident:{id}` | Đội cứu hộ cập nhật trạng thái nhiệm vụ |
| `ReceiveTrafficHotspot` | `operators`, `rescuers` | Điểm nghẽn mới / được giải tỏa |
| `ReceiveEscalationAlert` | `operators`, `admins`, `incident:{id}` | Cảnh báo leo thang sự cố quá hạn |

#### 9.2. Tracking Hub — Định vị GPS thời gian thực (`/hubs/tracking`)
* **URL**: `http://localhost:5000/hubs/tracking?access_token=<JWT_TOKEN>`
* **Client gọi lên Server (Invoke)**:
  * `SubscribeIncident(incidentId)` / `UnsubscribeIncident(incidentId)` — người báo theo dõi xe.
  * `UpdateLocation(message)` — **chỉ `RescueStaff` / `Admin`**, gửi định kỳ 3–5 giây:
    ```json
    {
      "rescueUnitId": "3fa85f64-...",
      "incidentId": "d3b07384-...",
      "latitude": 10.7798,
      "longitude": 106.6972,
      "headingDegrees": 90,
      "speedKmh": 42
    }
    ```
* **Client lắng nghe từ Server (On)**:
  * `ReceiveRescueUnitLocation` (gửi tới `operators` và `incident:{incidentId}` nếu có) → payload `{ rescueUnitId, incidentId, latitude, longitude, headingDegrees, speedKmh, timestampUtc }`.

---

### PHÂN HỆ 10: QUẢN TRỊ VIÊN & THỐNG KÊ DASHBOARD (ADMIN STATS & BACK-OFFICE)

#### 10.1. Lấy toàn bộ số liệu thống kê & KPIs vận hành (`GET /api/dashboard/stats`)
* **Quyền hạn**: `Admin`, `Operator`
* **Mô tả**: Trả về bức tranh toàn cảnh của hệ thống phục vụ Dashboard điều hành trung tâm:
  - **Sự cố**: Tổng số, đang kích hoạt, chờ xử lý, đang điều phối, đã giải quyết, hủy, leo thang.
  - **Mức độ nghiêm trọng**: Đếm số lượng sự cố Cấp 3 (Thảm họa/Khẩn cấp), Cấp 2 (Trung bình), Cấp 1 (Nhẹ).
  - **Phương tiện cứu hộ**: Tổng số xe, đang sẵn sàng (Available), đang làm nhiệm vụ (OnMission), đang bảo dưỡng (Maintenance).
  - **Hạ tầng trạm**: Tổng số trạm, số trạm đang hoạt động (Active).
  - **Nhân sự**: Tổng tài khoản, phân bổ Điều phối viên (Operator), Cứu hộ (RescueStaff), Người dân (Citizen), Quản trị viên (Admin).
  - **Chỉ số hiệu năng (KPIs)**: Thời gian phản hồi trung bình (phút), Tỷ lệ giải quyết hoàn tất sự cố (%).
  - **Sự cố gần đây**: Top các sự cố mới nhất kèm trạng thái và vị trí.
* **Response**: `200 OK`
```json
{
  "success": true,
  "message": "Lấy số liệu thống kê quản trị thành công.",
  "data": {
    "totalIncidents": 15,
    "activeIncidents": 12,
    "pendingIncidents": 6,
    "dispatchedIncidents": 1,
    "resolvedIncidents": 0,
    "cancelledIncidents": 3,
    "escalatedIncidents": 0,
    "criticalLevel3Incidents": 0,
    "moderateLevel2Incidents": 2,
    "minorLevel1Incidents": 2,
    "totalRescueUnits": 6,
    "availableUnits": 5,
    "onMissionUnits": 1,
    "maintenanceUnits": 0,
    "totalStations": 2,
    "activeStations": 2,
    "totalUsers": 11,
    "totalCitizens": 7,
    "totalOperators": 1,
    "totalRescueStaff": 1,
    "totalAdmins": 2,
    "averageResponseTimeMinutes": 0.0,
    "incidentResolutionRatePercent": 0.0,
    "recentIncidents": [
      {
        "id": "2df43391-ba46-4259-945b-1c4d6f3afc2b",
        "title": "Báo động SOS Khẩn cấp",
        "severity": "Unclassified",
        "status": "AiProcessed",
        "locationAddress": "Phường Long Trường, Thành phố Hồ Chí Minh",
        "createdAt": "2026-09-29T08:42:24.806676Z"
      }
    ]
  }
}
```

---

### PHÂN HỆ 11: QUẢN LÝ TRẠM CỨU HỘ (STATIONS)

| Method | Endpoint | Quyền hạn | Mô tả |
|---|---|---|---|
| GET | `/api/stations?activeOnly=false` | Công khai | Danh sách trạm |
| GET | `/api/stations/{id}` | Công khai | Chi tiết trạm |
| POST | `/api/stations` | `Admin` | Tạo trạm |
| PUT | `/api/stations/{id}` | `Admin` | Cập nhật trạm |
| DELETE | `/api/stations/{id}` | `Admin` | Xóa mềm trạm |
| GET | `/api/stations/{id}/staff` | Công khai | Nhân viên thuộc trạm |

* **Request Body (POST / PUT)**:
```json
{
  "name": "Trạm Cứu hộ Trung tâm Quận 1",
  "address": "12 Nguyễn Huệ, Quận 1, TP.HCM",
  "latitude": 10.7769,
  "longitude": 106.7009,
  "phoneNumber": "02838123456",
  "isActive": true
}
```

---

### PHÂN HỆ 12: QUẢN LÝ PHƯƠNG TIỆN CỨU HỘ (RESCUE UNITS)

> Link duy nhất: **`/api/rescue-units`** (link cũ `/api/RescueUnits` đã bị xóa).

| Method | Endpoint | Quyền hạn | Mô tả |
|---|---|---|---|
| GET | `/api/rescue-units?unitType=FireTruck&availableOnly=false` | Công khai | Danh sách xe (lọc theo loại / chỉ xe rảnh) |
| GET | `/api/rescue-units/{id}` | Công khai | Chi tiết xe |
| GET | `/api/rescue-units/station/{stationId}` | Công khai | Xe theo trạm |
| POST | `/api/rescue-units` | `Admin`, `Operator` | Thêm xe |
| PUT | `/api/rescue-units/{id}` | `Admin`, `Operator` | Cập nhật xe |
| PUT | `/api/rescue-units/{id}/location` | `Admin`, `Operator`, `RescueStaff` | Cập nhật GPS (REST, thay cho SignalR nếu cần) |
| PUT | `/api/rescue-units/{id}/status` | `Admin`, `Operator`, `RescueStaff` | Cập nhật trạng thái xe |
| DELETE | `/api/rescue-units/{id}` | `Admin` | Xóa mềm xe |

* **Body tạo xe (POST)**:
```json
{
  "plateNumber": "51A-115.89",
  "unitType": "Ambulance",
  "stationId": "a1b2c3d4-...",
  "initialLat": 10.7769,
  "initialLng": 106.7009
}
```
* **Body cập nhật GPS**: `{ "latitude": 10.7798, "longitude": 106.6972 }`
* **Body cập nhật trạng thái** (`Available`, `Dispatched`, `OnScene`, `Returning`, `Maintenance`): `{ "status": "Maintenance" }`

---

### PHÂN HỆ 13: QUẢN LÝ TÀI KHOẢN, TRẠM & TỔ LÀM VIỆC (USER ADMINISTRATION)

| Method | Endpoint | Quyền hạn | Mô tả |
|---|---|---|---|
| GET | `/api/users?pageIndex=1&pageSize=10&search=&role=&status=` | `Admin`, `Operator` | Danh sách tài khoản (phân trang, lọc) |
| GET | `/api/users/{id}` | `Admin`, `Operator` | Chi tiết tài khoản |
| POST | `/api/users` | `Admin`, `Operator` | Tạo tài khoản kèm vai trò |
| PUT | `/api/users/{id}` | `Admin`, `Operator` | Cập nhật thông tin / vai trò / trạng thái |
| DELETE | `/api/users/{id}` | `Admin` | Xóa mềm tài khoản |
| GET | `/api/users/unassigned-staff?pageIndex=1&pageSize=20&search=` | `Admin`, `Operator` | Nhân viên cứu hộ đang hoạt động **chưa thuộc trạm nào** (mọi Operator đều xem được). Chỉ trả thông tin liên hệ: `id`, `fullName`, `email`, `phoneNumber`, `avatarUrl`, `role`, `status`; không có CCCD / hồ sơ y tế. `pageSize` tối đa 100 |
| PUT | `/api/users/{id}/assign-station-team` | `Admin`, `Operator` | Gán nhân viên vào trạm và Tổ làm việc |
| GET | `/api/users/station/{stationId}` | `Admin`, `Operator`, `RescueStaff` | Nhân viên của trạm kèm Tổ |
| GET | `/api/users/my-team` | `RescueStaff`, `Operator`, `Admin` | Tổ làm việc, đồng đội và xe của trạm mình. Có `stationCode`; thành viên và `stationOperator` có `staffCode` |

* **Body tạo tài khoản (POST)** (`role`: `Citizen`, `Operator`, `RescueStaff`, `Admin`):
```json
{
  "fullName": "Phạm Văn Cứu",
  "email": "staff02@emergencydispatch.com",
  "password": "Staff@123456",
  "phoneNumber": "0907000222",
  "role": "RescueStaff",
  "stationId": "a1b2c3d4-..."
}
```
* **Body gán trạm & tổ**:
```json
{
  "stationId": "a1b2c3d4-...",
  "teamName": "Tổ phản ứng nhanh số 1"
}
```

---

## 4. BẢNG TRA CỨU ENUMS (DÀNH CHO TYPESCRIPT / INTERFACES)

FE copy các enum này vào mã nguồn Frontend / Mobile để khớp 100% kiểu dữ liệu:

```typescript
// Mức độ nghiêm trọng của sự cố (chuẩn 3 cấp + Reject)
export enum SeverityLevel {
  Unclassified = "Unclassified", // 0: Bác bỏ / AI lỗi / chưa phân loại (Cần Operator xem xét khẩn)
  Level1 = "Level1",             // 1: Nhẹ (cháy rác, va chạm nhẹ)
  Level2 = "Level2",             // 2: Trung bình (cháy 1 xe/1 phòng, tai nạn có người bị thương)
  Level3 = "Level3",             // 3: Khẩn cấp cao nhất (cháy lớn, nhiều nạn nhân) — tự động leo thang
}

// Trạng thái sự cố
export enum IncidentStatus {
  Pending = "Pending",           // Vừa gửi, đang chờ xử lý
  AiProcessing = "AiProcessing", // Đang được AI phân tích
  AiProcessed = "AiProcessed",   // AI đã phân tích xong, chờ Operator duyệt
  Verified = "Verified",         // Operator đã xác minh (Sẵn sàng điều phối)
  Dispatched = "Dispatched",     // Đã phân công đội cứu hộ
  InProgress = "InProgress",     // Đội đang đến hoặc xử lý tại hiện trường
  Completed = "Completed",       // Đã giải quyết xong
  Cancelled = "Cancelled",       // Hủy sự cố (báo sai/trùng)
  // Linked = 9: báo cáo tự gom vào sự cố đang xử lý gần đó (BR-07), không vào hàng đợi — xem mục 12.3
  Escalated = "Escalated",       // Bị leo thang lên cấp cao hơn
}

// Vai trò người dùng
export enum UserRole {
  Citizen = "Citizen",           // Người dân
  Operator = "Operator",         // Điều phối viên
  RescueStaff = "RescueStaff",   // Nhân viên đội cứu hộ
  Admin = "Admin",               // Quản trị viên
}

// Loại phương tiện truyền thông
export enum MediaType {
  Photo = "Photo",
  Video = "Video",
  Audio = "Audio",
}

// Loại xe cứu hộ
export enum RescueUnitType {
  Ambulance = "Ambulance",
  FireTruck = "FireTruck",
  LadderTruck = "LadderTruck",
  RescueBoat = "RescueBoat",
  HeavyRescueVehicle = "HeavyRescueVehicle",
  PolicePatrol = "PolicePatrol",
}

// Trạng thái xe cứu hộ
export enum RescueUnitStatus {
  Available = "Available",
  Dispatched = "Dispatched",
  OnScene = "OnScene",
  Returning = "Returning",
  Maintenance = "Maintenance",
}

// Trạng thái lượt phân công
export enum DispatchAssignmentStatus {
  Dispatched = "Dispatched",
  Accepted = "Accepted",
  EnRoute = "EnRoute",
  OnScene = "OnScene",
  Completed = "Completed",
  Cancelled = "Cancelled",
}

// Thuật toán gợi ý điều phối
export enum DispatchAlgorithm {
  NearestAvailable = "NearestAvailable",
  LoadAware = "LoadAware",
}

// Mức độ ùn tắc
export enum TrafficCongestionLevel {
  Low = "Low",
  Moderate = "Moderate",
  Severe = "Severe",
  Blocked = "Blocked",
}
```

---

## 5. CODE MẪU TÍCH HỢP AXIOS (CLIENT CODE EXAMPLE)

### 5.1. Khởi tạo Axios Instance có gắn Token tự động
```typescript
import axios from 'axios';

const api = axios.create({
  baseURL: 'http://localhost:5000/api', // Hoặc đổi sang IP máy chủ / Production
  headers: {
    'Content-Type': 'application/json',
  },
});

// Interceptor: Tự động đính kèm Token nếu đã đăng nhập
api.interceptors.request.use((config) => {
  const token = localStorage.getItem('accessToken');
  if (token) {
    config.headers.Authorization = `Bearer ${token}`;
  }
  return config;
});

export default api;
```

### 5.2. Ví dụ: Luồng gửi SOS kèm ảnh từ Giao diện Người dân
```typescript
async function submitSosReport(file: File, description: string, lat: number, lng: number, address: string) {
  try {
    let uploadedMediaUrl = '';

    // Bước 1: Upload ảnh nếu có
    if (file) {
      const formData = new FormData();
      formData.append('file', file);

      const uploadRes = await api.post('/media/upload', formData, {
        headers: { 'Content-Type': 'multipart/form-data' },
      });
      uploadedMediaUrl = uploadRes.data.data.url;
    }

    // Bước 2: Gửi báo cáo SOS tới Backend
    const incidentRes = await api.post('/incidents', {
      title: 'Báo cáo sự cố khẩn cấp',
      description: description,
      latitude: lat,
      longitude: lng,
      locationAddress: address,
      mediaUrls: uploadedMediaUrl ? [uploadedMediaUrl] : [],
    });

    // Kết quả AI sẽ đến sau qua SignalR / gọi lại GET /incidents/{id}
    console.log('Sự cố đã tạo:', incidentRes.data.data);
    return incidentRes.data.data;
  } catch (error) {
    console.error('Lỗi khi gửi SOS:', error);
    throw error;
  }
}
```

---

## 6. BẢNG TRA CỨU NHANH TOÀN BỘ ENDPOINT

| Phân hệ | Endpoint |
|---|---|
| Auth | `POST /api/auth/register` · `verify-email` · `resend-verification` · `forgot-password` · `reset-password` · `login` · `google` · `refresh` · `logout` · `change-password` |
| Users (cá nhân) | `GET/PUT /api/users/me` · `PUT /api/users/fcm-token` |
| Users (quản trị) | `GET/POST /api/users` · `GET/PUT/DELETE /api/users/{id}` · `PUT /api/users/{id}/assign-station-team` · `GET /api/users/station/{stationId}` · `GET /api/users/my-team` |
| Incidents | `POST /api/incidents` (= `/api/incidents/sos`) · `GET /api/incidents` · `GET /api/incidents/queue` · `GET /api/incidents/{id}` · `PUT /api/incidents/{id}/verify` · `PUT /api/incidents/{id}/cancel` |
| Incidents (sau tiếp nhận, mục 12) | `PUT /api/incidents/{id}/severity` · `GET /api/incidents/{id}/linked-reports` · `PUT /api/incidents/{id}/unlink` · `PUT /api/incidents/{id}/confirm-duplicate` · `GET/POST /api/incidents/{id}/supplements` · `GET /api/incidents/{id}/field-requests` |
| Field requests (mục 12.2) | `POST /api/dispatch/assignments/{id}/requests` · `GET /api/field-requests` · `PUT /api/field-requests/{id}/acknowledge` · `fulfill` · `decline` · `cancel` |
| Media | `POST /api/media/upload` |
| AI | `POST /api/ai/analyze` |
| Dispatch | `GET /api/dispatch/recommend` · `GET /api/dispatch/available-units` · `POST /api/dispatch/assign` · `GET /api/dispatch/assignments/{id}` · `GET /api/dispatch/assignments/incident/{incidentId}` · `GET /api/dispatch/tracking/incident/{incidentId}` · `GET /api/dispatch/my-assignments` · `PUT /api/dispatch/assignments/{id}/status` · `POST /api/dispatch/assignments/{id}/resolve` |
| Traffic | `POST /api/traffic/report` · `GET /api/traffic/active` · `PUT /api/traffic/{id}/resolve` |
| Escalation | `GET/POST /api/escalation/rules` · `GET/PUT/DELETE /api/escalation/rules/{id}` · `GET /api/escalation/logs` · `POST /api/escalation/trigger-check` |
| Stations | `GET/POST /api/stations` · `GET/PUT/DELETE /api/stations/{id}` · `GET /api/stations/{id}/staff` |
| Rescue Units | `GET/POST /api/rescue-units` · `GET/PUT/DELETE /api/rescue-units/{id}` · `GET /api/rescue-units/station/{stationId}` · `PUT /api/rescue-units/{id}/location` · `PUT /api/rescue-units/{id}/status` |
| Dashboard | `GET /api/dashboard/stats` |
| Localization | `GET /api/localization/info` |
| SignalR | `/hubs/incidents` · `/hubs/tracking` |

---

## 7. ENDPOINT MỚI / THAY ĐỔI THEO SRS (đợt 21/10/2026)

> Chi tiết body/response và việc FE/Mobile cần đổi: `FE_MOBILE_HANDOFF.md` mục 6 và 7. Mọi lỗi nghiệp vụ có thêm `errorCode`: `CONFLICT` (409), `FORBIDDEN` (403), `NOT_FOUND` (404), `TOO_MANY_REQUESTS` (429).
>
> **409 do ghi đồng thời (optimistic concurrency):** `Incident` và `DispatchAssignment` có kiểm tra phiên bản dòng (cột `xmin` của PostgreSQL). Nếu dữ liệu bị người khác / worker sửa giữa lúc đọc và lúc lưu (VD hai Operator cùng xác minh / hủy, Staff bấm nghiệm thu hai lần), API trả **409**, `errorCode: "CONFLICT"`, `message` = "Sự cố vừa được người khác cập nhật. Vui lòng tải lại và thử lại." (hoặc "Nhiệm vụ vừa được cập nhật từ thiết bị khác…"). Không có dữ liệu nào bị ghi một nửa; với `POST /api/dispatch/assign`, xe đã giữ chỗ được trả về `Available`.

| Phân hệ | Endpoint | Quyền | Ghi chú |
|---|---|---|---|
| Incidents | `GET /api/incidents`, `GET /api/incidents/queue` | Operator, Admin | Trước đây công khai |
| Incidents | `GET /api/incidents/{id}` | Đăng nhập | Citizen chỉ xem sự cố của mình; số điện thoại bị che trừ người báo |
| Incidents | `PUT /api/incidents/{id}/verify` | Operator, Admin | Ghi đè mức độ AI bắt buộc `operatorNotes` ≥ 5 ký tự |
| Incidents | `PUT /api/incidents/{id}/cancel` | Citizen (của mình, trước khi điều xe), Operator, Admin | Bỏ công khai |
| Incidents | `PUT /api/incidents/{id}/lock`, `DELETE /api/incidents/{id}/lock` | Operator, Admin | Khóa mềm 2 phút (BR-15) |
| Incidents | `POST /api/incidents/{id}/reveal-phone` | Operator, Admin, RescueStaff đang làm nhiệm vụ | Ghi Audit Trail |
| Incidents | `POST /api/incidents/{id}/block-reporter` | Operator, Admin | Chặn số báo khống (BR-05) |
| Incidents | `GET /api/incidents/my-reports` | Citizen | FR-CIT-05 |
| Incidents | `GET /api/incidents/{id}/audit-trail` | Operator, Admin | |
| Audit | `GET /api/audit-trail` | Admin | Lọc theo incident/actor/action/thời gian |
| Dispatch | `POST /api/dispatch/assign` | Operator, Admin | Nhận `rescueUnitIds[]`, trả mảng; giới hạn số xe theo mức độ; 409 nếu xe bị giao trước |
| Dispatch | `POST /api/dispatch/assignments/{id}/reject` | RescueStaff, Operator, Admin | Lý do bắt buộc (BR-22) |
| Dispatch | `PUT /api/dispatch/assignments/{id}/status` | RescueStaff (xe của trạm mình), Operator, Admin | Thứ tự bắt buộc Accepted → EnRoute → OnScene |
| Dispatch | `POST /api/dispatch/assignments/{id}/resolve` | RescueStaff, Operator, Admin | Bắt buộc ảnh + `victimsAssistedCount`; sự cố chỉ đóng khi mọi xe xong; xe CoolDown 5 phút |
| Dispatch | `GET /api/dispatch/tracking/incident/{id}`, `GET /api/dispatch/assignments/incident/{id}` | Người báo, Operator, Admin, RescueStaff của trạm được giao | Bỏ công khai; tracking có `units[]` |
| Dispatch | `GET /api/dispatch/recommend` | Operator, Admin | Load-Aware theo BR-11, bán kính tự mở rộng (BR-12); `maxDistanceKm` tùy chọn |
| Stations | `GET/POST /api/stations/{id}/teams`, `PUT/DELETE /api/stations/{id}/teams/{teamId}` | Xem: Admin, Operator, RescueStaff · Sửa: Admin, Operator | Tổ làm việc |
| Stations | `GET /api/stations/{id}/staff` | Admin, Operator, RescueStaff | Trước đây công khai |
| Users | `POST /api/users/{id}/lock`, `POST /api/users/{id}/unlock` | Admin | Operator chỉ quản lý được RescueStaff |
| Blocked numbers | `GET /api/blocked-numbers`, `POST /api/blocked-numbers/{id}/unblock`, `POST /api/blocked-numbers/{id}/extend` | Xem: Admin, Operator · Sửa: Admin | |
| Settings | `GET/PUT /api/settings/escalation`, `GET/PUT /api/settings/dispatch`, `GET /api/settings/defaults` | Xem: Admin, Operator · Sửa: Admin | |
| Notifications | `GET /api/notifications`, `GET /api/notifications/unread-count`, `PUT /api/notifications/{id}/read`, `PUT /api/notifications/read-all` | Đăng nhập | Realtime `ReceiveNotification` |
| Benchmark | `GET /api/benchmark/telemetry-summary` | Admin, Operator | Số liệu RQ2/RQ3 |

**SignalR:** `/hubs/incidents` và `/hubs/tracking` bắt buộc token; `SubscribeIncident` kiểm tra quyền; `UpdateLocation` chỉ cho xe thuộc trạm của nhân viên. Thêm sự kiện `ReceiveNotification`.

**Enum mới:** `RescueUnitStatus.CoolDown`, `RescueUnitStatus.OutOfService`, `DispatchAssignmentStatus.Rejected`, `IncidentEventType` (`None`, `FireExplosion`, `TrafficAccident`), `CrewRole`, `BlockDuration`, `BlockedNumberStatus`, `AuditAction.PhoneRevealed`, `AuditAction.ReporterBlocked`.

**Giới hạn:** SOS 5 lần/phút/IP và 1 sự cố đang hoạt động / 3 phút / tài khoản hoặc SĐT; mô tả SOS ≤ 4000 ký tự; đăng nhập 10 lần/phút/IP; sai mật khẩu 5 lần khóa 15 phút.



---

## 8. ADMIN: QUYỀN XEM ĐỘI XE, NHẬT KÝ QUẢN TRỊ, KHÓA TỨC THÌ, BÁO CÁO, TRƯỞNG TRẠM (đợt 22/10/2026)

### 8.1. Quyền xem đội xe / trạm

| Endpoint | Trước | Nay |
|---|---|---|
| `GET /api/rescue-units` | Công khai | **Admin, Operator** |
| `GET /api/rescue-units/{id}` | Công khai | Admin, Operator; RescueStaff chỉ xe trạm mình (403) |
| `GET /api/rescue-units/station/{stationId}` | Công khai | Admin, Operator; RescueStaff chỉ trạm mình (403) |
| `PUT /api/rescue-units/{id}/location`, `/status` | RescueStaff sửa được xe mọi trạm | RescueStaff chỉ xe trạm mình (403); lỗi nghiệp vụ trả 400 thay vì 500 |
| `GET /api/stations`, `/api/stations/{id}` | Công khai, lộ xe + email/SĐT nhân sự | Bắt buộc đăng nhập. Ai không quản lý trạm đó (Citizen, nhân viên trạm khác) nhận `rescueUnits: []`, `staffMembers: []`, `activeUnitsCount/staffCount = 0` |
| `GET /api/stations/{id}/staff`, `/teams`, `GET /api/users/station/{stationId}` | RescueStaff xem mọi trạm | RescueStaff chỉ trạm mình (403) |

Citizen chỉ thấy xe được phân công cho sự cố của mình qua `GET /api/dispatch/tracking/incident/{id}` (không đổi). Thêm/sửa xe: Admin, Operator; xóa xe: Admin.

### 8.2. Operator phụ trách trạm

`POST/PUT /api/stations` nhận thêm `headOperatorId` (tùy chọn). Phải là tài khoản **Operator đang hoạt động**, nếu không thì trả 400. `StationResponseDto` có thêm `headOperatorId`, `headOperatorName`, `headOperatorPhone`. Xóa tài khoản Operator thì các trạm do người đó làm trưởng sẽ bỏ trống Operator phụ trách trạm.

### 8.3. Cấu hình leo thang (Admin chỉnh qua API)

- **Ngưỡng thời gian và bán kính:** `GET/PUT /api/settings/escalation` (Admin sửa, Operator xem):
  ```json
  { "dayThresholdMinutes": 5, "nightThresholdMinutes": 2.5, "nightStart": "22:00", "nightEnd": "06:00", "radiusMultiplier": 2, "maxRadiusKm": 30 }
  ```
- **Quy tắc:** `/api/escalation/rules` chỉ còn `minSeverityLevel` (1–3, Level 0 luôn được quét), `notifyRoles`, `isActive`, `description`.
  - `notifyRoles` là mảng JSON gồm `Admin`, `Operator`, `RescueStaff`. Giá trị khác trả 400.
  - Trường này **nay có tác dụng thật**: trước đây hệ thống luôn báo cho Operator và Admin.
- **Bỏ khỏi quy tắc:** `timeoutMinutes`, `expandRadiusPercent` (trước đây không có tác dụng). Response thêm các trường chỉ đọc `effectiveDayThresholdMinutes`, `effectiveNightThresholdMinutes`, `effectiveNightStart`, `effectiveNightEnd`, `effectiveRadiusMultiplier`, `effectiveMaxRadiusKm`.

### 8.4. Nhật ký thao tác quản trị (BR-AD-06)

`GET /api/audit-trail/system?entityType=&entityId=&actorId=&action=&from=&to=&pageIndex=&pageSize=` (Admin)

Mỗi dòng: `{ id, actorId, actorName, actorRole, action, entityType, entityId, entityName, description, oldValueJson, newValueJson, ipAddress, timestamp }`.

| `entityType` | Thao tác được ghi |
|---|---|
| `Station` | Created, Updated, Deleted |
| `RescueUnit` | Created, Updated, StatusChanged, Deleted |
| `User` | Created, Updated, Deleted, Locked, Unlocked, StationAssigned |
| `StationTeam` | Created, Updated, Deleted |
| `Settings` | SettingsUpdated (`entityName` = `escalation` / `dispatch`) |
| `EscalationRule` | Created, Updated, Deleted |
| `BlockedNumber` | Unblocked, BlockExtended |
| `Report` | Exported |

Nhật ký thao tác trên sự cố vẫn ở `GET /api/audit-trail` như trước.

### 8.5. Khóa tài khoản có hiệu lực ngay

- Mỗi request có token, backend so token với trạng thái tài khoản (bộ nhớ đệm 60 giây, bị xóa ngay khi Admin thay đổi). Token bị từ chối (**401**) khi tài khoản bị **khóa / xóa / tạm ngưng**, **đổi role**, hoặc **đổi trạm**. Header `X-Auth-Error` (đã URL-encode) chứa lý do, ví dụ "Tài khoản đã bị khóa.".
- SignalR gửi sự kiện **`ForceLogout`** `{ reason }` tới người bị khóa / xóa / đổi quyền / đổi trạm. Mọi lời gọi hub từ kết nối cũ đều bị từ chối và kết nối bị đóng.
- Đổi trạm hoặc đổi role thì client chỉ cần `POST /api/auth/refresh` để lấy token mới. Riêng khóa tài khoản thì refresh token cũng đã bị thu hồi.

### 8.6. Lịch sử sự cố đã đóng & xuất báo cáo (Admin)

| Endpoint | Mô tả |
|---|---|
| `GET /api/reports/incidents` | Lịch sử sự cố `Completed` / `Cancelled`, phân trang (tối đa 100 / trang) |
| `GET /api/reports/incidents/summary` | Tổng, hoàn thành, hủy, số lượng theo mức độ, thời gian phản ứng / xử lý trung bình |
| `GET /api/reports/incidents/export?format=Csv\|Pdf` | Tải file (tối đa 5000 dòng). CSV UTF-8 có BOM (mở thẳng bằng Excel), PDF khổ A4 ngang. Tên file trong `Content-Disposition` |

Bộ lọc chung (query): `from`, `to` (UTC, theo thời điểm **báo cáo**), `stationId` (trạm có xe tham gia), `status` = `All|Completed|Cancelled`, `severity`, `search` (tiêu đề / địa chỉ), `pageIndex`, `pageSize`. Nếu `from > to` thì trả 400.

Mỗi dòng: `{ id, title, locationAddress, severity, aiSeverityScore, status, cancellationReason, resolutionSummary, reportedAt, verifiedAt, firstDispatchedAt, firstArrivedAt, closedAt, responseMinutes, resolutionMinutes, verifiedByName, closedByName, stations[], units[] }`.

**CORS** đã cho phép client đọc header `X-Auth-Error` và `Content-Disposition`.


---

## 9. VẬN HÀNH THEO TRẠM: MỖI OPERATOR PHỤ TRÁCH 1 TRẠM (đợt 22/10/2026)

Migration `Station_Scoped_Operations` đã áp lên Neon.

### 9.1. Mô hình
- Một khu vực phục vụ (VD: KCNC) có nhiều trạm. **Mỗi trạm 1 Operator phụ trách** (`Station.headOperatorId`, unique). Mỗi Operator chỉ phụ trách 1 trạm.
- Gán Operator phụ trách trạm qua `PUT /api/stations/{id}` (`headOperatorId`) sẽ tự đặt `user.stationId` của Operator. Operator cũ bị gỡ trạm.
  - Gán một Operator đang phụ trách trạm khác thì trả **400**.
  - Token của cả 2 Operator bị hủy (401). Client gọi `refresh` để lấy claim `StationId` mới.
- `POST/PUT /api/users` (Admin) với `role = Operator`, `stationId = X` thì tự thành Operator phụ trách trạm X. Trạm X đã có Operator thì trả 400.

### 9.2. Phạm vi của Operator (Admin không giới hạn)

| Chức năng | Operator |
|---|---|
| Hàng đợi `GET /api/incidents/queue`, danh sách `GET /api/incidents` | Chỉ sự cố có `responsibleStationId` = trạm mình (hoặc chưa xác định trạm) |
| `lock`, `verify`, `cancel`, `reveal-phone`, `block-reporter`, `audit-trail`, `recommend`, `assign`, `transfer` | Chỉ sự cố trạm mình; trạm khác trả **403** "Sự cố này thuộc trạm khác phụ trách." |
| `GET /api/incidents/{id}` | Sự cố trạm mình, hoặc sự cố có xe trạm mình đang hỗ trợ |
| Tài khoản | Chỉ tạo/sửa `RescueStaff`; nhân viên **luôn thuộc trạm mình** (bỏ qua `stationId` client gửi). `GET /api/users` chỉ trả nhân sự trạm mình |
| `assign-station-team` | Chỉ kéo nhân viên **chưa có trạm** về trạm mình, hoặc sắp xếp trong trạm mình |
| Tổ `/api/stations/{id}/teams`, nhân sự `/api/stations/{id}/staff`, `/api/users/station/{id}` | Chỉ trạm mình |
| Xe | Thêm / sửa / đổi trạng thái **xe trạm mình**. Chuyển xe sang trạm khác và xóa xe chỉ Admin. **Xem** vị trí, trạng thái xe mọi trạm (live map, điều hỗ trợ) |
| `GET /api/stations/{id}` trạm khác | Chỉ thông tin công khai (không có xe, nhân sự) |

### 9.3. Trạm phụ trách sự cố
- Khi SOS được tạo: chọn trạm đang hoạt động, chưa bị xóa có **quãng đường bộ từ trạm đến sự cố ngắn nhất**, tra bằng OSRM `/table`. Không dùng `coverageRadiusKm` để lọc hay ưu tiên trạm. Nếu quãng đường bằng nhau, ưu tiên thời gian di chuyển ngắn hơn rồi ID trạm để kết quả ổn định.
- Tự gán trạm cho báo cáo giao thông và sự cố do Admin tạo cũng dùng quy tắc trên; Operator tạo sự cố vẫn giao cho trạm của Operator. Báo cáo được gom trùng vẫn theo trạm của sự cố gốc.
- Tối đa 2 giây cho lần tra đường bộ. Nếu chỉ một số trạm có tuyến hợp lệ, chỉ so sánh các tuyến đó, không trộn km đường bộ với km chim bay. Nếu không lấy được tuyến hợp lệ, chọn trạm gần theo tọa độ để không chặn tiếp nhận; log cảnh báo ghi rõ đây là kết quả dự phòng xấp xỉ. Nếu chỉ có một trạm hợp lệ thì giao trạm đó, không cần tra tuyến để so sánh.
- **English:** Automatic station assignment uses the shortest available station-to-incident road distance from OSRM, independent of station coverage radii. Equal distances use travel time, then station ID. The lookup has a 2-second budget; unavailable routes are excluded while valid road routes exist. If no valid route is available, a clearly logged straight-line fallback keeps intake available. A single eligible station requires no route comparison. The system-wide service-area policy and Operator-owned manual intake remain separate.
- `IncidentResponseDto` thêm `responsibleStationId`, `responsibleStationName`, `isOutOfServiceArea`, `distanceOutsideAreaKm`.
- **Chuyển trạm:** `POST /api/incidents/{id}/transfer` `{ "stationId": "...", "reason": "≥ 5 ký tự" }` (Operator trạm đang phụ trách / Admin). Khóa mềm được nhả. Ghi audit `TransferredStation`. Operator trạm nhận được báo realtime và có thông báo.
- **Điều xe xuyên trạm (Load-Aware):** `recommend` vẫn trả xe mọi trạm, mỗi xe có `isSupportUnit`. Khi `assign` xe trạm khác: Operator trạm có xe nhận `ReceiveSupportDispatched` và thông báo "XE TRẠM BẠN ĐƯỢC ĐIỀU HỖ TRỢ". Staff trạm đó nhận lệnh như bình thường.
- **Leo thang:**
  - Cấp 1 (quá ngưỡng): báo Operator trạm phụ trách + Admin (`ReceiveEscalationAlert`, `tier: 1`).
  - **Cấp 2 (quá gấp đôi ngưỡng, BR-17):** báo **mọi Operator** + Admin (`tier: 2`).

### 9.4. Staff
- `GET /api/users/my-team` thêm `stationOperator { id, fullName, phoneNumber, email, avatarUrl }`.
- Staff chỉ xem sự cố / tracking / `SubscribeIncident` khi **xe trạm mình đang làm nhiệm vụ** của sự cố đó, hoặc vừa hoàn tất ≤ 30 phút. Trước đây staff mọi trạm xem được chi tiết mọi sự cố.
- `GET /api/dispatch/tracking/incident/{id}`: dùng chung cho Citizen (sự cố của mình) và Staff (được phân công). Trả tuyến đường bộ của từng xe.

### 9.5. Khu vực phục vụ

| Endpoint | Quyền |
|---|---|
| `GET /api/settings/service-area` | **Công khai** (app Citizen cảnh báo trước khi gửi) |
| `PUT /api/settings/service-area` | Admin |

```json
{ "enabled": true, "name": "Khu Công nghệ cao", "centerLat": 10.8411, "centerLng": 106.8098, "radiusKm": 10 }
```

SOS ngoài bán kính **vẫn được tiếp nhận** và giao trạm gần nhất, kèm `isOutOfServiceArea = true`, `distanceOutsideAreaKm`. Backend gửi realtime `ReceiveOutOfAreaAlert` và thông báo khẩn tới Operator trạm đó + Admin. Mặc định `enabled = false` cho tới khi Admin cấu hình.

### 9.6. Chỉ đường đường bộ (OSRM)
- `recommend`: thêm `roadDistanceKm`, `roadDurationMinutes`, `isApproximate`. ETA = thời gian đường bộ + 2 phút xuất xe. Cost Load-Aware dùng quãng đường đường bộ.
- `tracking`: `routeTrajectory` là tuyến đường bộ thật (hàng trăm điểm), `distanceKm` / `estimatedArrivalMinutes` theo đường bộ. Thêm `isApproximateRoute` (true = máy chủ chỉ đường lỗi, chỉ có đoạn thẳng 2 điểm → **vẽ nét đứt**). Đã **bỏ đường cong giả**.
- Cấu hình `Routing:OsrmBaseUrl`. Hướng dẫn tự host Docker xem `README.md`.

### 9.7. SignalR — nhóm và sự kiện
Nhóm tự gán khi kết nối `/hubs/incidents`:
- `operators`: mọi Operator + Admin.
- `operators:station:{id}`: Operator của trạm.
- `admins`: Admin.
- `station:{id}`: nhân viên trạm.

| Sự kiện | Người nhận |
|---|---|
| `ReceiveNewIncident`, `ReceiveIncidentUpdate` | Operator trạm phụ trách + Admin (sự cố chưa có trạm → mọi Operator) |
| `ReceiveJobAssigned` | **Chỉ staff trạm có xe** (trước đây mọi staff mọi trạm) + Operator trạm phụ trách / trạm có xe + Admin |
| `ReceiveAssignmentStatus` | Như trên + nhóm `incident:{id}` (bản rút gọn) |
| `ReceiveEscalationAlert` | Cấp 1: trạm phụ trách + Admin; cấp 2: mọi Operator |
| **`ReceiveOutOfAreaAlert`** | Operator trạm phụ trách + Admin |
| **`ReceiveSupportDispatched`** | Operator trạm có xe được điều hỗ trợ |
| **`ReceiveIncidentTransferred`** | Operator trạm cũ, trạm mới, Admin (trạm mới nhận thêm `ReceiveNewIncident`) |
| **`ReceiveRescueUnitStatus`** | Mọi Operator / Admin + staff trạm có xe. Phát khi giao xe, đổi tiến độ, hoàn tất (CoolDown), **hết CoolDown**, đổi tay |
| `ReceiveNotification`, `ForceLogout` | Từng người dùng |


---

## 10. SỬA THEO GAP ANALYSIS CỦA FE (đợt 23/10/2026)

Migration `Incident_Cancellation_EventType` đã áp lên Neon.

### 10.1. Hủy sự cố — `PUT /api/incidents/{id}/cancel`
Body: `{ "reason": "…", "reasonCode": "FalseReport|Duplicate|TestReport|Other" }`. `reasonCode` chỉ dành cho Operator / Admin; Citizen tự hủy luôn là `CitizenCancelled`.
- **Không còn ghi đè** `verifiedAt`, `verifiedByUserId`, `operatorNotes`.
- `IncidentResponseDto` thêm `cancellationReason`, `cancelledAt`, `cancelledByUserId`, `cancelledByName`, `cancellationNote`.
- Ghi `IncidentStatusHistory` + `IncidentAuditTrail` (`Cancelled`). Nhả khóa mềm.
- Chỉ thu hồi các lượt **đang hoạt động**: lượt đã từ chối / hoàn tất giữ nguyên, không đụng tới xe của chúng.
- Xe được thu hồi phát `ReceiveRescueUnitStatus`.
- Dữ liệu cũ: migration khôi phục `verifiedAt` / `verifiedByUserId` / `operatorNotes` thật từ lịch sử trạng thái (lần xác minh gốc), và tách thông tin hủy sang các cột mới.

### 10.2. Xác minh — `PUT /api/incidents/{id}/verify`
```json
{ "confirmedSeverity": "Level3", "confirmedEventType": "FireExplosion", "operatorNotes": "≥ 5 ký tự khi cần", "adjustedTitle": null }
```
- `confirmedEventType` (`FireExplosion` / `TrafficAccident`) **bắt buộc khi loại sự cố hiện tại là `None`** (AI không xác định hoặc không có ảnh) → nếu thiếu trả 400.
- `operatorNotes` ≥ 5 ký tự bắt buộc khi: ghi đè mức độ AI, **hoặc sự cố đang `Unclassified`** (kể cả SOS không ảnh).
- Sửa loại sự cố so với AI được ghi audit `SeverityOverridden`.
- `IncidentResponseDto.eventType` = loại đã xác nhận. Gợi ý xe dùng loại này để khớp chủng loại xe (BR-13).

### 10.3. Lọc nhiều trạng thái — `GET /api/incidents`
`?statuses=Verified,Dispatched,InProgress,Escalated&pageSize=200`. `pageSize` tối đa 200 (các danh sách khác vẫn 50). Trạng thái sai trả 400. `status` cũ vẫn dùng được.

### 10.4. `GET /api/dispatch/assignments/active` (Operator, Admin)
Mọi lượt `Dispatched` / `Accepted` / `EnRoute` / `OnScene` kèm sự cố, xe, trạm.
- Operator: sự cố trạm mình **hoặc** xe trạm mình (xe đi hỗ trợ).
- Admin: toàn bộ.

### 10.5. `GET /api/rescue-units`
Thêm `stationId`, `status` (ngoài `unitType`, `availableOnly`). Admin chuyển xe sang trạm khác thì **tọa độ xe = tọa độ trạm mới**. Migration đã đưa các xe rảnh nằm sai trạm về đúng trạm.

### 10.6. Realtime khóa mềm — `ReceiveIncidentLock`
Payload `{ incidentId, lockedByOperatorId, lockedByOperatorName, lockExpiresAt, changedAt }`; `lockedByOperatorId = null` → đã nhả. Gửi tới Operator trạm phụ trách + Admin khi khóa / gia hạn / nhả / chuyển trạm / hủy.

### 10.7. Hạ thang
Sự cố `Escalated` được giao xe hoặc có đơn vị nhận lệnh thì:
- Ghi audit **`DeEscalated`**.
- Đóng các lượt leo thang (`EscalationLog.resolvedAt`, `resolutionTimeMs`).
- Phát `ReceiveIncidentUpdate`.

### 10.8. Tự hủy sự cố quá hạn
Worker quét mỗi giờ: sự cố `Pending` / `AiProcessing` / `AiProcessed` **chưa xác minh** quá `AutoExpireHours` (mặc định 24, trong `PUT /api/settings/dispatch`, khoảng 1–168) → `Cancelled`, `cancellationReason = AutoExpired`, kèm audit. Sự cố đã xác minh / đã điều xe không bao giờ bị tự hủy.

### 10.9. Dữ liệu thực nghiệm từng sự cố — `GET /api/benchmark/incidents?from&to&format=Json|Csv`
Mỗi dòng gồm các nhóm trường sau:
- Mốc thời gian: `createdAt`, `aiProcessedAt`, `verifiedAt`, `firstDispatchAt`, `firstAcceptedAt`, `firstArrivedAt`, `closedAt`.
- AI: `aiModelLatencyMs`, `aiSeverity`, `aiEventType`.
- Xác nhận và điều phối: `confirmedSeverity`, `confirmedEventType`, `wasAiOverridden`, `algorithm`, `unitsDispatched`, `cancellationReason`.
- Độ trễ suy ra: `tAiMs`, `tOperatorMs`, `tDispatchMs`, `tResponseMs`, `tResolutionMs`.
- Nguồn: `source` (`CitizenApp` hoặc kênh Operator tự tạo, xem 10.10). Sự cố Operator tự tạo có `tOperatorMs = null` và **không** được tính vào `tOperator` của `telemetry-summary`. CSV thêm cột `source` ở cuối.

Dùng cho RQ2 / RQ3. CSV có giờ dạng ISO-8601 UTC.

### 10.10. Operator tự tạo sự cố — `POST /api/incidents/operator` (Operator, Admin)
Dùng khi Operator biết có sự cố từ bên ngoài (điện thoại, bộ đàm, camera, nhân viên nhìn thấy) mà **chưa có ai gửi SOS qua app**.
- Sự cố được **xác minh ngay** theo loại và mức độ Operator chọn, **không qua AI**, trạng thái `Verified`, `verifiedBy` là Operator.
- Trạm phụ trách: Operator → **trạm của Operator** (để điều được xe ngay). Admin → trạm gần vị trí nhất như SOS.
- Truyền `rescueUnitIds` để **điều xe luôn**. Nếu điều xe thất bại (xe vừa bị giao nơi khác…), sự cố **vẫn được tạo**, response có `dispatchSucceeded = false` và `dispatchMessage`; Operator chọn xe khác qua `POST /api/dispatch/assign`.

```json
{
  "title": "Cháy kho hàng khu B",          // tùy chọn, mặc định "Sự cố tại <địa chỉ>"
  "description": "…",                      // tùy chọn, ≤ 4000 ký tự
  "latitude": 10.73, "longitude": 106.72,
  "locationAddress": "Kho hàng khu B",     // bắt buộc
  "source": "PhoneCall",                   // bắt buộc: PhoneCall | Radio | Cctv | FieldObservation | Other
  "eventType": "FireExplosion",            // bắt buộc: FireExplosion | TrafficAccident
  "severity": "Level3",                    // bắt buộc: Level1 | Level2 | Level3
  "operatorNotes": "Bảo vệ gọi báo cháy kho, khói đen lớn",  // bắt buộc, ≥ 5 ký tự
  "reporterName": "Bảo vệ ca đêm",         // tùy chọn (người báo tin)
  "reporterPhone": "0912345678",           // tùy chọn, SĐT Việt Nam
  "mediaUrls": [],                         // tùy chọn, URL từ POST /api/media/upload, tối đa 5
  "rescueUnitIds": ["<guid>"],             // tùy chọn: điều xe luôn
  "algorithm": "NearestAvailable",         // tùy chọn, ghi lại cho RQ2
  "dispatchNotes": "…"                     // tùy chọn
}
```
Response `data`: `{ incident: IncidentResponseDto, assignments: [...], dispatchSucceeded: null|true|false, dispatchMessage }`. `IncidentResponseDto` có thêm trường `source` (sự cố từ SOS là `CitizenApp`). Audit trail ghi `CreatedByOperator`. Realtime: `ReceiveNewIncident` như SOS, rồi `ReceiveJobAssigned` nếu có điều xe.


---

## 11. BỔ SUNG REALTIME (đợt 23/10/2026)

| Sự kiện | Hub | Phát khi | Người nhận | Payload |
|---|---|---|---|---|
| `ReceiveRescueUnitLocation` | `/hubs/tracking` | Gửi GPS qua hub `UpdateLocation` **hoặc** `PUT /api/rescue-units/{id}/location` (trước đây REST không phát) | Mọi Operator / Admin, nhân viên trạm có xe, người theo dõi sự cố xe đang xử lý | `{ rescueUnitId, plateNumber, stationId, incidentId, latitude, longitude, headingDegrees, speedKmh, timestampUtc }` |
| `ReceiveRescueUnitStatus` | `/hubs/incidents` | Thêm: khi **tạo xe** và **xóa xe** | Mọi Operator / Admin, nhân viên trạm | Thêm `unitType`, `latitude`, `longitude`, `isDeleted` |
| `ReceiveIncidentUpdate` | `/hubs/incidents` | Thêm: khi worker **leo thang** sự cố (`status = Escalated`) | Operator trạm phụ trách + Admin | `IncidentResponseDto` (rút gọn) |
| **`ReceiveTeamChanged`** | `/hubs/incidents` | Tạo / sửa / xóa tổ; gán / gỡ nhân viên khỏi trạm hoặc tổ | Nhân viên trạm, Operator trạm, Admin | `{ stationId, teamId, teamName, action: Created\|Updated\|Deleted\|MembersChanged, staffId, changedAt }` |
| **`ReceiveSettingsChanged`** | `/hubs/incidents` | `PUT /api/settings/escalation`, `/dispatch`, `/service-area` | `serviceArea`: mọi kết nối trên `/hubs/incidents` (gồm Citizen); các key khác: Operator / Admin | `{ key: escalation\|dispatch\|serviceArea, updatedAt, updatedByName }` |
| **`ReceiveNotificationRead`** | `/hubs/incidents` | `PUT /api/notifications/{id}/read`, `/read-all` | Chính người dùng (mọi thiết bị) | `{ notificationIds[], all, unreadCount }` |

Về `incidentId` của vị trí xe: **server tự gắn** từ lượt phân công đang chạy của xe; giá trị `incidentId` client gửi lên hub bị bỏ qua. Vì vậy Citizen / Staff đã `SubscribeIncident` trên `/hubs/tracking` luôn nhận được vị trí xe của sự cố, và client không thể đẩy vị trí vào sự cố khác.

`PUT /api/rescue-units/{id}/location` nhận thêm `headingDegrees` (0–360) và `speedKmh` (0–300), đều tùy chọn.

---

## 12. SAU TIẾP NHẬN: ĐỔI MỨC ĐỘ, YÊU CẦU HIỆN TRƯỜNG, GOM BÁO CÁO TRÙNG, BỔ SUNG THÔNG TIN (đợt 04/11/2026)

Mọi thao tác dưới đây đều ghi `IncidentAuditTrail` của sự cố (xem `GET /api/incidents/{id}/audit-trail`). `AuditAction` mới: `SeverityChanged = 19`, `FieldRequestCreated = 20`, `FieldRequestAcknowledged = 21`, `FieldRequestFulfilled = 22`, `FieldRequestDeclined = 23`, `FieldRequestCancelled = 24`, `FieldRequestEscalated = 25`, `ReportLinked = 26`, `ReportUnlinked = 27`, `DuplicateConfirmed = 28`, `SupplementAdded = 29`, `LinkedReportsRestored = 30`.

### 12.1. Đổi mức độ sau khi xác minh — `PUT /api/incidents/{id}/severity` (Operator, Admin)

Dùng khi tình hình hiện trường thay đổi (cháy lan, đã khống chế…). Chỉ áp dụng cho sự cố **đã xác minh** và đang xử lý (`Verified`, `Dispatched`, `InProgress`, `Escalated` có `verifiedAt`). Sự cố chưa xác minh dùng `PUT /verify`.

```json
{ "newSeverity": "Level3", "newEventType": "FireExplosion", "reason": "Cháy lan sang nhà bên" }
```

* `newSeverity`: `Level1`–`Level3`. `newEventType` tùy chọn (`FireExplosion` / `TrafficAccident`). `reason` bắt buộc ≥ 5 ký tự.
* 400 khi lý do ngắn, mức không hợp lệ, trạng thái không cho phép, hoặc không có gì thay đổi. 403 khác trạm. 409 khi Operator khác đang giữ khóa.
* Thành công: phát `ReceiveIncidentUpdate`; báo staff các trạm có xe đang xử lý (nâng mức → ưu tiên cao). Nếu hạ mức mà đang có nhiều hơn 1 xe, `message` nhắc có thể rút bớt xe.

### 12.2. Yêu cầu từ hiện trường (Field Request)

Đội cứu hộ gửi về trung tâm khi cần **chi viện thêm xe (`Backup`)** hoặc **vấn đề khác (`Other`)**.

`FieldRequestType`: `Backup = 0`, `Other = 1`. `FieldRequestStatus`: `Open = 0`, `Acknowledged = 1`, `Fulfilled = 2`, `Declined = 3`, `Cancelled = 4`.

| Method | Route | Quyền | Mô tả |
|---|---|---|---|
| POST | `/api/dispatch/assignments/{assignmentId}/requests` | RescueStaff (trạm của xe) | Gửi yêu cầu. Lượt điều phối phải `Accepted` / `EnRoute` / `OnScene` |
| GET | `/api/field-requests` | Operator, Admin | Yêu cầu đang mở (Open / Acknowledged), cũ nhất trước. Operator thấy yêu cầu của sự cố trạm mình **và** của xe trạm mình đi hỗ trợ |
| GET | `/api/incidents/{incidentId}/field-requests` | Operator, Admin, RescueStaff | Toàn bộ yêu cầu của sự cố (staff chỉ thấy của xe trạm mình) |
| PUT | `/api/field-requests/{id}/acknowledge` | Operator, Admin | Đã tiếp nhận, đang xử lý |
| PUT | `/api/field-requests/{id}/fulfill` | Operator, Admin | Đã đáp ứng. Body tùy chọn `{ "note": "..." }` (≤ 500) |
| PUT | `/api/field-requests/{id}/decline` | Operator, Admin | Từ chối. Body `{ "note": "lý do ≥ 5 ký tự" }` |
| PUT | `/api/field-requests/{id}/cancel` | RescueStaff (trạm của xe) | Đội tự hủy khi không cần nữa. Body tùy chọn `{ "note": "..." }` |

Body tạo yêu cầu:

```json
{ "type": "Backup", "quantity": 2, "requestedUnitType": "Ambulance", "description": "Có 2 người bị bỏng" }
{ "type": "Other", "description": "Cần cảnh sát chặn đường" }
```

* `Backup`: `quantity` 1–5, `requestedUnitType` tùy chọn (null = để Operator chọn), `description` tùy chọn. `Other`: `description` bắt buộc ≥ 5 ký tự. `description` ≤ 1000.
* 409 nếu lượt điều phối đã có một yêu cầu **cùng loại** đang mở.
* Giao xe theo yêu cầu Backup: gọi `POST /api/dispatch/assign` kèm **`fieldRequestId`**. Khi đó được vượt giới hạn 1 xe của Level 1–2 mà không cần `allowExtraUnits` / `notes`, và yêu cầu tự chuyển `Fulfilled` (ghi chú gồm biển số xe vừa điều). Level 3 vẫn tối đa 5 xe.
* Quá hạn: worker leo thang (chu kỳ 30 s) kiểm tra yêu cầu `Open` / `Acknowledged` chưa xử lý quá **`escalation.fieldRequestThresholdMinutes`** (mặc định 3 phút, Admin chỉnh qua `PUT /api/settings/escalation`, > 0, bước 0.5). Đặt `escalatedAt`, ghi audit, thông báo Admin + Operator hai trạm liên quan (loại `Escalation`, ưu tiên cao), phát realtime `Escalated`. Mỗi yêu cầu chỉ báo một lần. Yêu cầu của sự cố đã đóng / lượt điều phối đã kết thúc thì tự hủy.
* Realtime **`ReceiveFieldRequest`** (Hub `/hubs/incidents`): `{ action: Created|Acknowledged|Fulfilled|Declined|Cancelled|Escalated, request: FieldRequestDto, changedAt }`. Gửi tới nhóm trạm của xe và Operator trạm phụ trách / trạm của xe + Admin.

`FieldRequestDto`: `id, incidentId, incidentTitle, incidentAddress, incidentSeverity, responsibleStationId, assignmentId, rescueUnitId, plateNumber, unitStationId, requestedByUserId, requestedByName, type, status, requestedUnitType, quantity, description, createdAt, acknowledgedByUserId, acknowledgedAt, resolvedByUserId, resolvedAt, responseNote, escalatedAt, ageMinutes`.

### 12.3. Gom báo cáo trùng (BR-07)

SOS mới tự **gom** vào một sự cố đang mở khi đồng thời: cách ≤ `radiusMeters`, sự cố gốc có báo cáo trong `windowMinutes` gần nhất, và **cùng loại** nếu cả hai đều biết loại (thứ tự xác định loại: Operator xác nhận → AI thành công → `reportedEventType` người báo chọn → từ khóa mô tả "cháy / khói / nổ" hoặc "tai nạn / va chạm / đâm"). Chọn sự cố gần nhất. Không gom vào một báo cáo đang gom khác.

Báo cáo được gom:

* `status = Linked (9)`, `linkedToIncidentId` = sự cố gốc, nhận trạm phụ trách của sự cố gốc.
* **Không** chạy TriageVL, **không** vào hàng đợi Operator, **không** phát `ReceiveNewIncident`. Có ảnh thì chỉ kiểm tra nhanh bằng YOLO; YOLO nhận ra loại **khác** loại sự cố gốc → tự tách và chạy AI đầy đủ.
* Response `POST /api/incidents/sos` có thêm `linkedTo` để app hiện "Sự cố này đã được báo, đội … đang xử lý" và nút **"Đây là sự cố khác"**:

```json
"linkedTo": { "incidentId": "…", "title": "…", "locationAddress": "…", "eventType": "FireExplosion", "status": "Dispatched", "distanceMeters": 50, "assignedUnitPlates": ["51B-003.14"] }
```

* Sự cố gốc có `linkedReportCount` (số báo cáo đang gom). Gốc hoàn tất → các báo cáo gom tự đóng (`Cancelled`, lý do `Duplicate`). Gốc bị hủy → các báo cáo gom quay về hàng đợi (giữ thời điểm báo gốc). Người báo tự hủy báo cáo gom → bộ đếm của gốc giảm.

`CreateIncidentDto` nhận thêm **`reportedEventType`** tùy chọn (`FireExplosion` / `TrafficAccident`; giá trị khác → 400) — app nên cho người dân chọn "Cháy nổ / Tai nạn" để gom chính xác hơn.

| Method | Route | Quyền | Mô tả |
|---|---|---|---|
| GET | `/api/incidents/{id}/linked-reports` | Operator, Admin | Báo cáo đã gom vào sự cố. Mỗi dòng: `incidentId, status, reportedAt, linkedAt, distanceMeters, description, locationAddress, latitude, longitude, reporterName, maskedReporterPhone, reportedEventType, quickCheckEventType, isOutlier, mediaUrls` |
| PUT | `/api/incidents/{id}/unlink` | Operator / Admin trạm phụ trách, người báo (đăng nhập), hoặc khách gửi `guestCancellationToken` | Tách thành sự cố riêng → quay lại hàng đợi (có ảnh thì chạy AI). Body `{ "reason": "…", "guestCancellationToken": "…" }` đều tùy chọn |
| PUT | `/api/incidents/{id}/confirm-duplicate` | Operator, Admin | Xác nhận đúng là trùng → đóng báo cáo (`Cancelled`, `Duplicate`), giữ `linkedToIncidentId`. Body tùy chọn `{ "note": "…" }` |

`isOutlier = true` khi báo cáo cách gốc hơn 70% bán kính gom, hoặc loại người báo chọn / loại YOLO khác loại sự cố gốc → Operator nên kiểm tra và tách nếu cần.

Cấu hình (Admin): `GET /api/settings/duplicate-detection` (Operator, Admin), `PUT /api/settings/duplicate-detection` (Admin):

```json
{ "enabled": true, "radiusMeters": 200, "windowMinutes": 15 }
```

`radiusMeters` 20–2000, `windowMinutes` 1–120. Tắt `enabled` → mọi SOS vào hàng đợi như trước.

### 12.4. Người báo bổ sung thông tin

| Method | Route | Quyền | Mô tả |
|---|---|---|---|
| POST | `/api/incidents/{id}/supplements` | Người báo (đăng nhập) hoặc khách gửi `guestCancellationToken` | Thêm ghi chú / ảnh mới cho SOS của mình |
| GET | `/api/incidents/{id}/supplements` | Người xem được sự cố (người báo, Operator / Admin trạm, staff có xe) | Danh sách bổ sung của sự cố **và** của các báo cáo đã gom vào nó |

```json
{ "note": "Có người kẹt tầng 2", "mediaUrls": ["https://res.cloudinary.com/…/a.jpg"], "guestCancellationToken": "…" }
```

* Cần `note` hoặc ít nhất 1 ảnh. `note` ≤ 4000. Tối đa 5 media, phải là URL do `POST /api/media/upload` trả về.
* Sự cố đã `Completed` / `Cancelled` → 400. Tối đa 20 lần bổ sung mỗi sự cố → 429.
* Báo cáo đang `Linked` → thông tin chuyển tới sự cố gốc (`targetIncidentId` trong response), nơi đội đang xử lý.
* Thành công: audit `SupplementAdded` trên sự cố nhận, realtime **`ReceiveIncidentSupplement`** (Operator trạm phụ trách + nhóm trạm có xe đang xử lý + người theo dõi), push cho staff các trạm có xe đang xử lý.
* Rate limit riêng `incident-followup`: 10 lần / phút / tài khoản hoặc IP (dùng chung cho `unlink` và `supplements`, không ăn vào hạn mức SOS).

`IncidentSupplementDto`: `id, incidentId, targetIncidentId, note, mediaUrls, reporterName, createdAt`.

### 12.5. Thay đổi trên `IncidentResponseDto`

Thêm `reportedEventType`, `linkedReportCount`, `linkedToIncidentId` (khi `Linked` hoặc đã đóng vì `Duplicate`), `linkedTo` (chỉ có trong response tạo SOS được gom).

---

## 13. DANH MỤC LOẠI SỰ CỐ / LOẠI XE, LOẠI "KHÁC", AI TỰ ĐIỀU PHỐI (đợt 09/11/2026)

### 13.1 Danh mục
| Method | Endpoint | Quyền | Mô tả |
|---|---|---|---|
| GET | `/api/incident-types` | Công khai | Loại sự cố đang dùng (kèm `unitRules`); `?includeInactive=true` (Admin) |
| POST | `/api/incident-types` | Admin | Thêm loại: `{ code, nameVi, nameEn, description?, icon?, color?, category, isActive, displayOrder }` |
| PUT | `/api/incident-types/{id}` | Admin | Sửa (không đổi `code`; loại hệ thống không đổi `category`) |
| DELETE | `/api/incident-types/{id}` | Admin | Xóa loại không phải hệ thống, chưa được dùng (đang dùng → 409) |
| PUT | `/api/incident-types/{id}/dispatch-plan` | Admin | Kế hoạch điều xe theo mức: `{ levels: [{ severity: Level1..Level3, units: [{ unitTypeCode, quantity (1–5), priority? }] }] }`, tổng mỗi mức ≤ 5. Response `dispatchPlan` luôn đủ 3 mức (cập nhật 10/11) |
| GET | `/api/rescue-unit-types` | Đăng nhập | Loại xe; `?includeInactive=true` (Admin) |
| POST / PUT / DELETE | `/api/rescue-unit-types[/{id}]` | Admin | Tương tự loại sự cố (không có `category`) |

Seed hệ thống:
- 6 loại xe cũ (giữ nguyên mã).
- 3 loại sự cố `FireExplosion`, `TrafficAccident`, `Other`.
- Loại mẫu `FloodDrowning` (nhóm Other).
- Quy tắc loại xe lấy từ luật BR-13 cũ.

`RescueUnit.unitType` và `FieldRequest.requestedUnitType` là mã trong danh mục (JSON của 6 loại cũ không đổi).

### 13.2 Loại sự cố trên sự cố
- `CreateIncidentDto.incidentTypeCode`, `CreateOperatorIncidentDto.incidentTypeCode`, `VerifyIncidentDto.confirmedIncidentTypeCode`, `ChangeSeverityDto.newIncidentTypeCode`: mã danh mục (tùy chọn). Nhóm (`eventType`) lấy theo `category` của loại.
- `eventType` / `reportedEventType` / `confirmedEventType` / `newEventType` nhận thêm `Other`.
- Nhóm `Other`:
  - AI chưa nhận diện được: nếu người báo chọn Khác mà AI không nhận ra thì giữ `eventType = Other`;
  - không tự điều phối;
  - chống trùng không gom hai báo cáo Khác có loại chi tiết khác nhau.
- Gợi ý xe (`/api/dispatch/recommend`) lọc loại xe theo quy tắc của loại sự cố. Chưa có quy tắc thì dùng luật dự phòng theo nhóm và từ khóa.
- (10/11) Kế hoạch theo đúng từng mức (mức chưa cấu hình → mức thấp hơn gần nhất). Số xe chuẩn BR-14 của Level 1–2 = tổng kế hoạch mức đó; Level 3 tối đa 5. AI tự điều phối điều đúng số xe theo kế hoạch, thiếu xe thì điều một phần và ghi chú để Operator bổ sung.

### 13.3 AI tự điều phối
- Cấu hình trong `PUT /api/settings/dispatch`: `autoDispatchEnabled` (mặc định false), `autoDispatchMinConfidence` (mặc định 0.90), `autoDispatchDuplicateRadiusMeters` (500), `autoDispatchDuplicateWindowMinutes` (30).
- Điều kiện:
  - sự cố `AiProcessed`, chưa xác minh;
  - không bị gom, trong khu vực phục vụ;
  - nhóm FireExplosion / TrafficAccident, Level 1–3;
  - người báo không chọn Khác;
  - không Operator nào đang giữ khóa;
  - AI thành công với `confidenceSource` bắt đầu bằng `logprob` (chỉ TriageVL bản mới, không dùng OpenRouter);
  - độ tin cậy ≥ ngưỡng.
- Luồng:
  1. Khóa khu vực (advisory lock).
  2. Kiểm tra sự cố khác đã điều xe trong bán kính nghi trùng (không xét loại). Có thì `Skipped`, ghi `suspectedDuplicateOfIncidentId`.
  3. Chọn xe theo quy tắc + BR-14. Không còn xe thì `Skipped`.
  4. Hệ thống xác minh (`verifiedByUserId = null`).
  5. Phát lệnh (`assignedByUserId = null`, actor `AI_AutoDispatch`).
  6. Audit `AutoDispatched` / `AutoDispatchSkipped`.
  7. SignalR `ReceiveAutoDispatched` + thông báo cho Operator trạm phụ trách và Admin.
- Tạo SOS cũng khóa theo khu vực khi tìm sự cố gốc và lưu: hai SOS gần nhau gửi cùng lúc được gom đúng.

### 13.4 Độ tin cậy AI
`ai-service/ai_service.py` trả `confidence = p(token loại) × p(token mức độ)` lấy từ `output_scores` khi sinh, `confidence_source = "logprob"`, kèm `type_probability`, `severity_probability`. Không train lại model. Bản cũ không gửi `confidence_source` nên backend coi là `heuristic` và không tự điều phối.


## 14. GIAO SỰ CỐ THEO TỔ (đợt 17/11/2026)

- **Nguyên tắc:** sự cố giao cho tổ; chức năng của tổ = loại xe tổ phụ trách; xe là phương tiện tổ mang theo. Lượt điều phối lưu `StationTeamId` (chốt lúc phát lệnh, migration `Dispatch_By_Team`; lượt cũ được điền theo tổ hiện tại của xe).
- **Điều kiện tổ được giao:** có ≥ 1 nhân viên `RescueStaff` trạng thái `Active`; có xe đúng chức năng `Available`; không bận (không có lượt điều phối đang chạy, không có xe `Dispatched` / `OnScene` / `Returning`). Xe chưa gán tổ không được điều phối.
- **Mỗi tổ một chức năng (một xe) trong một sự cố.** Kế hoạch điều phối theo mức: `quantity` = số tổ của chức năng; số chuẩn BR-14 tính theo số tổ (bằng số xe).
- `GET /api/dispatch/recommend`: mỗi dòng là (tổ, chức năng) với xe gần nhất; thêm `stationTeamId`, `stationTeamName`, `teamStaffCount`.
- `POST /api/dispatch/assign`: thêm `teams: [{ "teamId": "...", "unitType": "FireTruck" }]`; `rescueUnitIds` vẫn nhận.
  ```json
  { "incidentId": "...", "teams": [ { "teamId": "...", "unitType": "FireTruck" }, { "teamId": "...", "unitType": "Ambulance" } ] }
  ```
- Lỗi: 400 xe chưa thuộc tổ / tổ không có nhân viên / tổ chọn hai lần / tổ không có xe đúng loại sẵn sàng; 409 tổ đang bận.
- `DispatchAssignmentResponseDto`: thêm `stationTeamId`, `stationTeamName`. `StationTeamDto`: thêm `functions`, `canBeAssigned`.
- AI tự điều phối chọn các tổ khác nhau theo kế hoạch (tổ gần nhất trước).


## 15. SỬA LỖI ĐỢT TEST 17/11/2026

- **Vị trí / trạng thái xe ghi theo cột:** `PUT /api/rescue-units/{id}/location` chỉ cập nhật `CurrentLat`, `CurrentLng`, `LastLocationUpdateAt` (ExecuteUpdate). Đổi trạng thái xe trong điều phối chỉ cập nhật `Status`, `CoolDownUntil`. Hết lỗi GPS ghi ngược trạng thái khi nghiệm thu chen giữa.
- **Gỡ kẹt xe:** `PUT /api/rescue-units/{id}/status` cho phép đưa xe đang ở trạng thái nhiệm vụ về Available / Maintenance / OutOfService khi xe không còn lượt điều phối đang chạy (audit ghi "Gỡ kẹt").
- **Kết thúc lượt cuối không qua nghiệm thu** (thu hồi qua `PUT /api/dispatch/assignments/{id}/status` = Cancelled, hoặc `POST .../reject`): khóa sự cố (`SELECT ... FOR UPDATE`), đọc lại các lượt từ DB, rồi:
  - còn lượt đang chạy → giữ nguyên;
  - hết lượt, có lượt Completed → đóng sự cố (`ResolutionSummary` = báo cáo nghiệm thu gần nhất, `ClosedByUserId` = người thu hồi / từ chối, `ResolutionTimeMs`), đóng báo cáo đã gom, báo người dân và Operator;
  - hết lượt, chưa có Completed → `Verified`.
- **AI không tự điều phối:** `AutoDispatchState.NotEligible = 3`, cột mới `Incidents.AutoDispatchReasonCode` (migration `Auto_Dispatch_Reason_Code`). `IncidentResponseDto.autoDispatchReasonCode`, `AutoDispatchEventDto.reasonCode`. NotEligible chỉ phát realtime, không gửi thông báo.


## 16. LỊCH SỬ BÁO CÁO NGHIỆM THU (17/11/2026)

- `GET /api/dispatch/completion-reports`: RescueStaff / Operator / Admin.
  - **Query:** `from`, `to`, `stationId` (Admin), `teamId`, `incidentId`, `search`, `pageIndex`, `pageSize` ≤ 100.
  - **Kết quả:** `PaginatedResultDto<CompletionReportHistoryItemDto>`, sắp theo `submittedAt` giảm dần.
  - **Phạm vi:** Operator bị giới hạn ở trạm mình (tổ / xe của trạm, hoặc sự cố trạm phụ trách); RescueStaff ở tổ mình hoặc báo cáo do mình nộp; Admin xem toàn bộ.
- `GET /api/dispatch/completion-reports/{id}`: cùng phạm vi, trả 403 / 404.
- `CompletionReportHistoryItemDto` = `CompletionReportDto` + thông tin sự cố (`incidentTitle`, `incidentAddress`, `incidentStatus`, `incidentSeverity`, `incidentClosedAt`), `stationId` / `stationName`, `submittedByName` và `units[]` (lượt / xe được báo cáo hoàn tất).
- `GET /api/dispatch/my-assignments` nay nạp kèm `rescueUnit`, `stationTeamName` và `completionReport` (ảnh, chữ ký); trước đây các trường này luôn null.

- `GET /api/incidents/my-reports`: `MyReportDto` có thêm `linkedToIncidentId`, `linkedToIncidentTitle`, `linkedToIncidentAddress`, `linkedToIncidentStatus`. Các trường này chỉ có giá trị khi báo cáo ở trạng thái Linked hoặc Cancelled + Duplicate.


## 17. MÃ HIỂN THỊ (17/11/2026)

- **Sự cố:** cột `Incidents.Number` (bigint, sequence `IncidentNumbers`) và `Incidents.Code` (`SC-yyMMdd-NNNN`, duy nhất), cấp tự động khi lưu sự cố mới (`ApplicationDbContext.SaveChanges`). Trả ở `code` (`IncidentResponseDto`, `MyReportDto`, `IncidentHistoryItemDto`, `LinkedToIncidentDto`) và `incidentCode` (lượt điều phối, báo cáo nghiệm thu, tracking, audit, escalation log / alert, số bị chặn).
- **Nhân sự:** cột `Users.StaffNumber` (sequence `StaffNumbers`), cấp khi lưu tài khoản không phải Citizen. Trả `staffCode` = `NV-NNNN` ở `UserDto`, `UserResponseDto`, `StationTeamMemberDto`.
- **Tổ:** `StationTeamDto.stationCode`, `stationName`.
- **Tìm kiếm:** `searchTerm` / `search` của danh sách sự cố, lịch sử sự cố và báo cáo nghiệm thu khớp cả mã sự cố. `GET /api/audit-trail?incidentCode=` lọc theo mã đủ (đúng một sự cố) hoặc một phần mã (VD `0042`, mọi sự cố có mã chứa chuỗi đó).
- **CSV / PDF báo cáo sự cố:** cột "Mã sự cố" dùng mã ngắn.
- **Migration `Display_Codes`:** cấp số / mã cho dữ liệu cũ theo `CreatedAt` và đẩy sequence qua giá trị lớn nhất.

## Thay đổi phạm vi hồ sơ khẩn cấp (22/10/2026)
* Đã bỏ danh sách nhiều người thân và cấu hình tin nhắn tự động; giữ một người liên hệ trong hồ sơ, Medical ID, Special Info và cơ chế song ngữ.
* Migration `Remove_Multiple_Emergency_Contacts_And_Sms` gỡ bảng/cột của chức năng đã bỏ. Trước khi gỡ, tài khoản chưa có cả ba trường liên hệ cũ sẽ được điền từ một liên hệ còn hiệu lực, ưu tiên primary.
* Các migration cũ giữ nguyên để bảo toàn lịch sử schema. Migration mới chưa được áp dụng trong lần chỉnh sửa này.
* Khi triển khai, sao lưu dữ liệu trước khi áp dụng: danh sách liên hệ phụ và cấu hình tin nhắn sẽ bị loại khỏi database. Down migration chỉ khôi phục cấu trúc, không khôi phục đầy đủ dữ liệu đã bỏ.
* API hiện tự chạy migration lúc khởi động; cần kiểm tra bản sao lưu và migration trước khi khởi động với database đang có dữ liệu.

## 18. Cập nhật 18/11/2026

- **Từ chối / thu hồi / đổi tiến độ** (`POST /api/dispatch/assignments/{id}/reject`, `PUT /api/dispatch/assignments/{id}/status`): lượt điều phối, trạng thái xe và nhật ký ghi trong một transaction có khóa sự cố. Hai thao tác đồng thời trên cùng lượt: một thành công, còn lại **409**, không lệch dữ liệu. Sự kiện realtime trạng thái xe phát sau khi commit.
- **Sự cố `Escalated` mất tổ cuối** (từ chối hoặc thu hồi): giữ `Escalated`, ghi nhật ký "cần điều phối tổ thay thế ngay", thông báo trung tâm ưu tiên cao.
- **`GET /api/dispatch/completion-reports`** (RescueStaff): thêm báo cáo của xe chưa gán tổ thuộc trạm mình.
- **`GET /api/users/my-team`**: `stationCode`, `staffCode` (thành viên, `stationOperator`). `GET /api/users/station/{stationId}/staff`: `staffCode`.
- **`GET /api/audit-trail?incidentCode=`**: nhận một phần mã.
- **Thông báo**: nội dung bắt đầu bằng mã sự cố `[SC-yyMMdd-NNNN]`.

## 19. Cập nhật 18/11/2026 (đợt 2)

- **Phạm vi trạm** cho Operator ở `PUT /api/dispatch/assignments/{id}/status`, `POST .../reject`, `POST .../resolve`: được thao tác khi sự cố chưa gán trạm, thuộc trạm mình, hoặc xe của lượt thuộc trạm mình; ngược lại **403**. Admin không giới hạn.
- **Quyền tổ** tính theo tổ lưu trên lượt (`StationTeamId` lúc phát lệnh), không theo tổ hiện tại của xe.
- **`GET /api/dispatch/assignments/{id}`**: thêm điều kiện cho phép — nhân viên tổ nhận lượt hoặc người nộp báo cáo nghiệm thu, không giới hạn thời gian.
- **`PUT /api/incidents/{id}/cancel`**: khóa sự cố; ghi `AssignmentStatusHistory` cho lượt bị thu hồi; realtime `ReceiveAssignmentStatus` (Cancelled) + push ưu tiên cao cho tổ; đóng log leo thang; tự hủy yêu cầu hiện trường. Sự cố vừa đóng trong lúc chờ khóa → **409**.
- **`PUT /api/incidents/{id}/verify`** sự cố đang leo thang: đóng log leo thang, audit `DeEscalated`.
- **Tổ đang bận**: `PUT/DELETE /api/stations/{id}/teams/{teamId}` → **409** khi bỏ thành viên / rút xe đang bận / xóa; `PUT /api/users/{id}/assign-station-team` → **400**. Xóa tổ là xóa mềm.
- **Xe giải tỏa điểm nghẽn**: `PUT /api/rescue-units/{id}/status`, `PUT /api/rescue-units/{id}` (đổi trạm/trạng thái), `DELETE /api/rescue-units/{id}` → **400**.
- **Yêu cầu hiện trường** tự hủy khi sự cố / lượt kết thúc; `GET /api/field-requests` bỏ yêu cầu của sự cố đã đóng.
- Migration dữ liệu `20261118014043_Close_Stale_Escalation_Logs`.

## 20. Cập nhật 19/11/2026

- **`GET /api/dispatch/my-assignments?scope=active|history|all`**: phạm vi theo tổ nhận lệnh lưu trên lượt (kể cả xe / tổ đã xóa mềm) + lượt có báo cáo do mình nộp. Không có `scope` → 50 lượt mới nhất. `scope` sai → 400.
- **Mới `GET /api/dispatch/my-assignments/history`** (`pageIndex`, `pageSize` 1–100, `from`, `to` theo `DispatchedAt`) → `PaginatedResultDto<DispatchAssignmentResponseDto>` các lượt đã kết thúc.
- **`DispatchAssignmentResponseDto`** thêm `stationTeamDeleted`, `rescueUnitDeleted`; `CompletionReportDto` / lịch sử báo cáo thêm `stationTeamDeleted`. Tên tổ, biển số của tổ / xe đã xóa mềm không còn null. `GET /api/dispatch/assignments/{id}`, `GET /api/dispatch/assignments/incident/{id}`, lịch sử báo cáo nghiệm thu đọc cả tổ / xe đã xóa mềm; báo cáo của tổ đã xóa vẫn hiện trong lịch sử trạm.
- **`POST /api/incidents`**: header `Idempotency-Key` hoặc body `idempotencyKey` (8–64 ký tự `[A-Za-z0-9_-]`). Gửi lại cùng khóa, cùng người gửi → 200 sự cố cũ, `idempotentReplay: true`; khóa của người khác → 409; sai định dạng → 400. Cột `Incidents.IdempotencyKey` (unique, migration `20261118045252_Incident_Idempotency_Key`).
- **Mới `GET /api/dispatch/assignments/{id}/route?fromLat&fromLng`** → `AssignmentRouteDto` (`points`, `steps[]` OSRM, `distanceKm`, `durationMinutes`, `isApproximate`). Quyền như `GET /api/dispatch/assignments/{id}`. Thiếu một trong hai tọa độ / ngoài phạm vi → 400; lượt không tồn tại → 404.
- **Thông báo song ngữ**: `Notifications.TitleEn`, `MessageEn`; `Users.UiLanguage` (migration `20261118050714_Bilingual_Notifications`). `GET /api/notifications` trả theo ngôn ngữ request; realtime / push theo `UiLanguage` của người nhận (ghi khi đăng nhập, khi `PUT /api/users/fcm-token`). **Mới `PUT /api/users/ui-language`** `{ "language": "vi" | "en" }`.
- **Push FCM**: token bị Firebase báo `Unregistered` / `SenderIdMismatch` được tự xóa khỏi tài khoản.
- **Chỉ đường**: khuyên tự host OSRM (README mục "Chỉ đường đường bộ"); `Routing:OsrmBaseUrl`.

## Thông báo khu vực có sự cố cho Citizen — 23/11/2026

**Người nhận:** mọi tài khoản `Role = Citizen`, `Status = Active`, chưa xóa. Đây là trạng thái tài khoản, không phải trạng thái online; không lọc theo GPS của người nhận.

**Điều kiện phát:** một trong hai bằng chứng đã được lưu thành công:

1. Operator/Admin xác minh có sự cố (`VerifiedByUserId`, `VerifiedAt`).
2. AI đã tự điều phối thành công (`AutoDispatchState = Dispatched`, lượt phân công không có `AssignedByUserId`) **và RescueStaff thực sự nhận nhiệm vụ** (`AcceptedAt` cùng lịch sử chuyển sang `Accepted` do RescueStaff thực hiện).

AI chỉ có độ tin cậy cao hoặc mới giao nhưng chưa được nhận chưa đủ điều kiện. Sự cố phải còn hiệu lực, mức 1–3, loại khác `None`, chưa xóa và không phải bản tin trùng được liên kết vào sự cố khác. Mỗi sự cố gốc chỉ tạo một thông báo; xác minh sau khi staff đã nhận không tạo thêm thông báo.

| API | Quyền | Mục đích |
| --- | --- | --- |
| `GET /api/settings/citizen-incident-alerts` | Đã đăng nhập (Citizen/RescueStaff/Operator/Admin); Guest nhận 401 | Đọc cấu hình theo `SettingsRecordDto`: `data.values.enabled`, `data.values.reportCooldownMinutes` (0–60; mặc định 3) và metadata |
| `PUT /api/settings/citizen-incident-alerts` | Admin | Gửi `{ "enabled": true, "reportCooldownMinutes": 3 }`; cooldown 0 tắt bước kiểm tra SOS liên tiếp, 1–60 là số phút. Ngoài khoảng trả 400, không lưu/phát sự kiện |
| `GET /api/citizen-incident-alerts?pageIndex=1&pageSize=20` | Citizen | Danh sách thông báo đã gửi vào hộp thư của chính người gọi, trong `ApiResponseDto.data` dạng phân trang |
| `GET /api/citizen-incident-alerts/{id}` | Citizen | Chi tiết thông báo an toàn; 404 nếu không thuộc người gọi |

Mặc định `enabled = true`. Migration khởi tạo/bật cấu hình cũ một lần với `enabledFromUtc` bằng thời điểm chạy migration (UTC); giữ nguyên mốc của cấu hình đã bật hợp lệ. Mốc được lưu trong DB, không đặt lại khi restart; Admin vẫn có thể tắt sau đó. Server tự đặt `enabledFromUtc` khi bật, không nhận thời gian do client tự đặt. Chỉ các lần xác nhận/tiếp nhận từ mốc này mới được phát; tắt rồi bật lại tạo mốc mới. Các thông báo đã xếp hàng vẫn được giữ và có thể tiếp tục gửi sau khi bật lại nếu sự cố/người nhận còn hợp lệ.

DTO chi tiết chỉ có `id`, `area`, `message`, `createdAt`. Nội dung Việt: **“Có sự cố tại {khu vực báo cáo}.”**; Anh: **“An incident has been reported at {reported area}.”** Khu vực lấy từ `LocationAddress`, loại bỏ HTML, URL, email và chuỗi giống số điện thoại; thiếu địa chỉ thì dùng tọa độ làm tròn ba chữ số thập phân. Không lấy tiêu đề, mô tả, ảnh, danh tính hoặc hồ sơ y tế người báo.

Thông báo hộp thư dùng `NotificationType.CitizenIncidentAlert = 6`, `incidentId = null`, `dataJson = {"type":"citizen_incident_alert","publicAlertId":"<guid>"}`. SignalR dùng sự kiện có sẵn `ReceiveNotification`. FCM data gồm `type = "CitizenIncidentAlert"`, `notificationId`, `publicAlertId`. Client mở API thông báo trên, không mở chi tiết sự cố riêng của người khác. Header `Accept-Language` chọn ngôn ngữ API; push/realtime theo `UiLanguage` của người nhận.

Worker kiểm tra khoảng 10 giây/lần, lưu hộp thư và hàng đợi cùng giao dịch trước khi gửi. Gửi FCM mức ưu tiên thường; không phát chuông khẩn cấp của đội cứu hộ. Gửi lỗi được thử lại tối đa 5 lượt với thời gian chờ tăng dần; không nhân bản bản ghi hộp thư. Không có FCM token vẫn đọc được hộp thư. Sau sự cố tiến trình, push có thể được nhà cung cấp nhận lặp lại; client nên khử trùng theo `notificationId`. Tắt cấu hình dừng việc tạo/gửi mới, không xóa thông báo đã có.

Migration: `20261123145602_AddCitizenIncidentAlerts`. Hướng dẫn kiểm tra: [CITIZEN_INCIDENT_ALERTS_TESTING.md](CITIZEN_INCIDENT_ALERTS_TESTING.md).

## Bản đồ sự cố cho Citizen — 24/11/2026

API riêng, yêu cầu JWT `Citizen` và kiểm tra tài khoản hiện tại còn `Active`, chưa xóa. Không yêu cầu Citizen online trước đó, thuộc nhóm nhận thông báo cũ hoặc ở gần sự cố. Bản đồ dùng cùng điều kiện xác nhận với thông báo: Operator/Admin đã xác minh, hoặc AI đã điều phối và có lịch sử RescueStaff nhận nhiệm vụ. Không công khai chỉ dựa vào confidence AI hay trạng thái đã giao nhưng chưa nhận.

Chỉ hiện sự cố gốc còn `Verified`, `Dispatched`, `InProgress`, `Escalated`, mức 1–3, loại khác `None`, tọa độ hợp lệ. Bản tin trùng, chưa xác nhận, đã hoàn tất/hủy/xóa không hiện. Quy tắc được đánh giá lại mỗi lần đọc; nếu không còn bằng chứng tiếp nhận hợp lệ thì marker cũng bị loại. **Bản đồ độc lập công tắc phát thông báo Citizen**: vẫn đọc được sự cố đang hoạt động khi `citizen-incident-alerts.enabled = false`, không phát thêm notification hoặc FCM.

| API | Kết quả |
| --- | --- |
| `GET /api/citizen-map/incidents?pageIndex=1&pageSize=100` | `ApiResponseDto<PaginatedResultDto<CitizenMapIncidentDto>>` |
| `GET /api/citizen-map/incidents?south=10.8&west=106.7&north=10.9&east=106.9` | Chỉ marker nằm trong vùng xem; vẫn có phân trang |
| `GET /api/citizen-map/incidents/{id}` | Một marker còn đủ điều kiện; không có/không công khai/đã kết thúc trả 404 |
| `GET /api/citizen-map/incidents/by-alert/{publicAlertId}` | Mở marker từ `publicAlertId` trong thông báo Citizen; 404 nếu không còn hiện trên bản đồ |

Mặc định `pageIndex=1`, `pageSize=100`; giới hạn 1–500. Trang/kích thước không hợp lệ trả 400. Có bộ lọc vùng thì phải gửi đủ bốn số hữu hạn: vĩ độ [-90,90], kinh độ [-180,180], `south <= north`; sai trả 400. `west > east` biểu thị vùng qua kinh tuyến 180°. Không đăng nhập trả 401; sai vai trò hoặc tài khoản không còn Active trả 403. Response không được cache dùng chung.

Marker chỉ có các trường sau; chuỗi và message theo `Accept-Language: vi/en`, các mã enum không dịch:

```json
{
  "id": "00000000-0000-0000-0000-000000000001",
  "latitude": 10.84,
  "longitude": 106.8,
  "area": "Đường D1, Khu Công nghệ cao",
  "message": "Có sự cố tại Đường D1, Khu Công nghệ cao.",
  "eventType": "TrafficAccident",
  "severity": "Level2",
  "status": "InProgress",
  "reportedAt": "2026-11-24T00:00:00Z",
  "updatedAt": null
}
```

`id` dùng định danh marker, **không cấp quyền mở API chi tiết sự cố riêng tư**. DTO không chứa tên/điện thoại người báo, ảnh, mô tả tự do, hồ sơ y tế, danh sách nhân sự hoặc xe. Khu vực được làm sạch như thông báo Citizen; không có địa chỉ thì dùng tọa độ làm tròn trong nhãn khu vực. Tọa độ marker vẫn là vị trí báo cáo.

**SignalR:** kết nối `/hubs/incidents` bằng Citizen JWT; gọi `SubscribeCitizenMap()` khi mở bản đồ, `UnsubscribeCitizenMap()` khi đóng. Subscribe kiểm tra Active ở DB và chỉ vào nhóm `citizen-map`, không vào các nhóm sự cố riêng tư.

Server phát `ReceiveCitizenMapChanged` khi tập marker hoặc dữ liệu marker thay đổi:

```json
{ "revision": "<sha256>", "changedAt": "2026-11-24T00:00:00Z" }
```

Đây là **tín hiệu tải lại**, không phải payload thêm/sửa marker. Worker quét khoảng 10 giây/lượt, không có cam kết độ trễ chính xác. Khi nhận sự kiện, client đọc lại API cho vùng đang xem và thay thế snapshot marker, gồm gỡ marker đã đóng/hủy. Phải đọc lại cả sau kết nối/subscribe/reconnect, không chờ sự kiện đầu tiên; có thể dùng polling dự phòng. `revision` chỉ so sánh bằng/khác, không phải số thứ tự thời gian. Nếu có nhiều trang, cần tải đủ trang cần hiển thị, không coi trang đầu là toàn bộ dữ liệu.

Không thêm migration cho bản đồ. Lookup `by-alert` sử dụng bảng thông báo từ migration Citizen trước đó; chức năng thông báo và quy tắc truy cập sự cố riêng tư giữ nguyên.


## Audio Evidence — một nội dung description/note duy nhất

Web/Mobile tự chuyển giọng nói thành chữ, điền vào cùng ô mô tả có thể chỉnh sửa. BE không có trường `transcript`/`transcriptionStatus` trong API; không cần dịch vụ STT ở server.

- Tạo SOS (`POST /api/incidents` hoặc `/sos`): toàn bộ nội dung nhập tay và lời nói nằm trong **`description`**, tối đa **4000 ký tự**. Operator tạo ca thủ công cũng nhận description <=4000.
- Bổ sung (`POST /api/incidents/{id}/supplements`): dùng **`note`** hiện có, tối đa **4000 ký tự**, không thêm một ô lời nói khác. BE giữ đầy đủ nội dung; chỉ thông báo push có đoạn xem trước ngắn để không vượt giới hạn notification.
- `audioAttachments` chỉ có `[{ "uploadToken": "..." }]`. Gửi thêm `transcript` trong phần tử audio sẽ bị từ chối (400), tránh âm thầm mất nội dung từ client cũ. `mediaUrls` chỉ chứa ảnh/video.
- `POST /api/media/upload` nhận ảnh/video như cũ hoặc audio <=5 MiB, >0–30 giây. MIME audio: mp4/m4a/x-m4a, mpeg/mp3, aac, webm, ogg, wav/x-wav/wave. Backend kiểm tra codec/thời lượng thực qua Cloudinary; video giả MIME audio bị từ chối. Mỗi request tối đa 1 audio, 5 attachment tổng cộng.
- Audio được lưu Cloudinary `authenticated`. URL gốc lưu trong DB không có chữ ký và không phát công khai được. Upload trả `uploadToken` có hạn 24 giờ, ràng buộc tài khoản nếu đã đăng nhập; receipt ẩn danh là bearer capability. Không log/chia sẻ receipt.
- Preview: `POST /api/media/audio/preview-url` với `{ "uploadToken": "..." }`.
- Nghe audio đã gắn vào ca: `GET /api/incidents/{incidentId}/audio/{mediaId}/playback-url`; audio bổ sung dùng `GET /api/incidents/{incidentId}/supplements/{supplementId}/audio/{mediaId}/playback-url`. JWT và quyền xem ca/supplement được kiểm tra trước khi ký URL. Response có `data.url`, `data.expiresAt`; URL có hạn **5 phút**, response no-store. Link trao quyền nghe cho người giữ link trong thời hạn đó.
- `mediaItems` và supplement `audioAttachments` chỉ trả metadata: id, mediaUrl, publicId, mediaType=Audio, mimeType, fileSizeBytes, durationSeconds. Nội dung đọc ở description/note, không đọc từ metadata audio.
- `GET /api/incidents/my-reports`: `mediaUrls` chỉ chứa ảnh/video chưa xóa. Trường mới `mediaItems: IncidentMediaDto[]` trả metadata tất cả media chưa xóa của chính báo cáo, gồm audio; không lấy media từ sự cố gốc của báo cáo trùng. Dùng `item.id` (không dùng `linkedToIncidentId`) và `mediaItems[].id` với `GET /api/incidents/{id}/audio/{mediaId}/playback-url`; player dùng `data.url` có hạn, không dùng URL audio private trực tiếp. Khi không có media, cả hai trường trả `[]`.
- `GET /api/incidents/{id}/linked-reports`: `mediaUrls` chỉ chứa ảnh/video chưa xóa, không có audio private. Luồng cấp playback URL và phân quyền chi tiết sự cố giữ nguyên.
- Qwen nhận ảnh + **description duy nhất**; YOLO chỉ nhận ảnh. Không có ảnh thì Pending/Unclassified cho Operator. Có audio nhưng description rỗng thì chặn tự điều phối bằng `audio-description-unavailable`, Operator nghe/xác nhận. Có mô tả không bỏ qua các điều kiện confidence/ensemble khác.
- Bổ sung sau SOS phát `ReceiveIncidentSupplement` cho Operator/crew có quyền, không tự điều phối lại. Nhóm theo dõi rộng chỉ nhận event có ID/thời gian để refetch; không nhận note, ảnh, tên người báo hay audio. Người báo trùng xem ca gốc không được thấy description/audio riêng tư. Bản đồ/thông báo khu vực Citizen không chứa nội dung ghi âm.
- Migration `20261125154731_UnifyIncidentDescription`: chuyển nội dung cột Transcript cũ vào Description, phần text trong JSON audio supplement vào Note; giữ dữ liệu cũ dài hơn limit mới, không chép trùng, giữ audio metadata rồi bỏ hai cột cũ. Giới hạn 4000 áp dụng cho request mới. Down giữ merged text và không thu hẹp Note về 1000.

Payload tạo SOS:

```json
{
  "description": "Tai nạn xe máy. Có hai người bị thương, cần cứu hộ.",
  "latitude": 10.84,
  "longitude": 106.80,
  "locationAddress": "Khu vực thử nghiệm",
  "mediaUrls": ["URL ảnh do BE upload trả về"],
  "audioAttachments": [{ "uploadToken": "token audio" }]
}
```

Chưa sửa giao diện Web/Mobile. Hướng dẫn và kết quả kiểm thử: [SOS_AUDIO_EVIDENCE_TESTING.md](SOS_AUDIO_EVIDENCE_TESTING.md).


### Cập nhật 26/11/2026: thời gian chờ gửi SOS cấu hình được

- `citizenIncidentAlerts.reportCooldownMinutes` là số nguyên 0–60, mặc định 3 khi JSON cũ chưa có trường. Không cần migration schema.
- `enabled` chỉ điều khiển thông báo khu vực Citizen; cooldown vẫn áp dụng khi `enabled = false`. `0` chỉ bỏ kiểm tra `HasRecentActiveIncidentAsync`, không bỏ blacklist, HTTP rate limit, idempotency hoặc quy tắc gom báo cáo trùng.
- GET `/api/settings/citizen-incident-alerts` yêu cầu JWT đăng nhập, bao gồm Citizen; chưa đăng nhập trả 401. PUT vẫn chỉ Admin. Đọc giá trị từ `data.values.reportCooldownMinutes`.
- Sau khi PUT thành công, giữ key `citizenIncidentAlerts`, audit và mốc `EnabledFromUtc` do server quản lý. `ReceiveSettingsChanged` với key này được phát một lần tới `Clients.All`, tương tự `serviceArea`. Các key quản trị khác vẫn chỉ Operator/Admin.
- FE/Mobile tải cấu hình sau khi đăng nhập, khi mở app với phiên hợp lệ, khi reconnect và khi nhận event có key `citizenIncidentAlerts`; cập nhật timer theo giá trị mới. Không gọi GET này cho Guest; HTTP 401 cần xử lý theo luồng đăng nhập. BE là nơi quyết định chặn và trả 429 kèm thông báo vi/en có số phút cấu hình.


## Per-model incident probability distributions (2026-12-15)

BE returns `data.aiClassification.modelProbabilities` on incident detail/list payloads that include AI classification.
Each item contains `model`, `probabilitySource`, `allProbabilities` (original 3 or 7 class scores), and
`incidentTypeProbabilities` (`fire`, `accident`, `none`). Values are fractions 0..1; multiply by 100 for display.
For seven-class CNNs, fire/accident totals sum L1-L3; the three-class YOLO label `reject` maps to `none`.
For example, a model distribution can be `{ "fire": 0.72, "accident": 0.25, "none": 0.03 }`.
Label the chart with its source model: these are classifier softmax scores, not consensus probabilities or calibrated guarantees.
`confidenceScore`, severity, and auto-dispatch voting continue to use their existing logic/top-1 confidence.
`ensembleVotes[]` also includes `allProbabilities` and `incidentTypeProbabilities` when available.

Persistence uses existing `RawResponse` (YOLO, including Dual-Engine envelopes) and `EnsembleVotesJson` (HTTP/ONNX CNNs).
No schema migration, model retraining, extra inference, or frontend changes are required by this BE change.
Old YOLO records with complete raw scores can be read; old CNN votes containing only top-1 scores remain null/absent.
Show an unavailable state when `modelProbabilities` is empty or scores are null; never invent the remaining percentages.
CNN distributions exist only when the CNN inference path actually runs. Detection vehicle counts and jam heuristic scores are excluded.


## TriageVL three-type distribution (2026-12-15)

The local AI service now scores complete JSON label continuations for `fire`, `accident`, and `none`,
including the closing quote, with the same photo, prompt, and active LoRA adapter. It sums token log-likelihoods
and normalizes over these three alternatives. `probability_source` is `logprob-label-sequence`.
These are relative closed-set scores, not calibrated incident probabilities or seven-class severity scores.
The original `confidence = type_probability * severity_probability` and auto-dispatch thresholds are unchanged.
The distribution may differ from the generated label/confidence; do not use it for dispatch eligibility.

AI responses add `all_probabilities`, `probability_source`, `probability_time_ms`, and `probability_error`.
BE exposes the Triage model in `aiClassification.modelProbabilities` and its `ensembleVotes[].allProbabilities`
when voting runs. `ensembleVotes[].probabilitySource` is separate from `confidenceSource`.
Raw JSON survives Dual-Engine consensus and existing storage columns; no database migration is required.
Old services, cloud fallback, disabled scoring or scoring failures provide no fabricated distribution.
FE reads each model's `incidentTypeProbabilities` and `probabilitySource` and multiplies fractions by 100.

Deploy `ai-service/ai_service.py` and `ai-service/triage_probabilities.py` together, then restart the AI service.
The updated Kaggle launcher copies the helper from the same dataset directory. `/health` reports version
`2026-12-15-class-probabilities` and `class_probability_mode`.
`AI_CLASS_PROBABILITIES=1` is the default; set `0` to disable extra scoring.
Three serial forward passes use `use_cache=False` and restricted `logits_to_keep`. Benchmark latency/VRAM again
on the actual GPU. `inference_time_ms` includes scoring; `probability_time_ms` isolates its overhead.
No retraining is required. Forward API: https://huggingface.co/docs/transformers/v5.19.0/model_doc/qwen2_5_vl
