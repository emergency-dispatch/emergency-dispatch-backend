# Emergency Dispatch Backend

Backend API cho hệ thống điều phối cấp cứu — ASP.NET Core 9.0 + Clean Architecture.

## Tech Stack

| Thành phần | Công nghệ |
|---|---|
| Framework | ASP.NET Core Web API (.NET 9.0) |
| Database | PostgreSQL + EF Core (Npgsql) |
| Auth | JWT Bearer (Access + Refresh Token) |
| Realtime | SignalR |
| API Docs | Swagger (Swashbuckle) |
| Image Storage | Cloudinary |
| Email | Gmail SMTP |

## Kiến trúc (Clean Architecture)

```
EmergencyDispatch.sln
├── EmergencyDispatch.Domain            # Entities, Enums, Repository Interfaces
├── EmergencyDispatch.Application       # DTOs, Service Interfaces, Business Logic
├── EmergencyDispatch.Infrastructure    # DbContext, Repositories, External Services
└── EmergencyDispatch.API               # Controllers, Hubs, Program.cs (DI + Middleware)
```

## Bắt đầu

### Yêu cầu
- .NET 9 SDK
- PostgreSQL
- Visual Studio 2022 / VS Code / Rider

### Chạy project
```bash
dotnet restore
dotnet build
dotnet run --project EmergencyDispatch.API
```

### Cấu hình bắt buộc trong `appsettings.json` (file không commit, mỗi người tự giữ)
```json
"JwtSettings": {
  "Key": "<chuỗi bí mật ≥ 32 ký tự>",
  "Issuer": "EmergencyDispatchAPI",
  "Audience": "EmergencyDispatchClient",
  "ExpireMinutes": 60
},
"Cors": {
  "AllowedOrigins": [ "https://<domain-web-khi-deploy>" ]
}
```
- Thiếu `JwtSettings:Key` hoặc key ngắn hơn 32 byte → API **không khởi động** (không còn key mặc định trong code).
- `ExpireHours` cũ vẫn đọc được, nhưng nên đổi sang `ExpireMinutes`.
- Bỏ trống `Cors:AllowedOrigins` khi chạy local: môi trường Development tự cho phép localhost và IP mạng LAN. Khi deploy **bắt buộc** điền domain web, nếu không trình duyệt sẽ bị chặn.

### AI service chạy trên Kaggle (ngrok)
Code AI service nằm ở [ai-service/](ai-service/README.md). Chạy `ai-service/kaggle_serve_ngrok.py` trên Kaggle (hướng dẫn ở đầu file). Cell in ra đoạn cấu hình, dán vào `appsettings.json`:
```json
"AiService": {
  "UseLocalModel": true,
  "LocalServiceUrl": "https://<ten>.ngrok-free.app/api/analyze-incident",
  "LocalTimeoutSeconds": 120,
  "ApiKey": "<khóa in ra trong notebook>"
}
```
- Backend gửi `ApiKey` qua header `X-AI-Service-Key`, kèm `ngrok-skip-browser-warning`. Bỏ trống `ApiKey` khi chạy AI service local.
- Phiên Kaggle tự tắt sau tối đa ~12 giờ. Khi không gọi được service, backend tự chuyển sang OpenRouter, rồi tới Unclassified.
- Không dùng secret ngrok domain tĩnh thì URL đổi mỗi lần chạy notebook: nhớ cập nhật `LocalServiceUrl`.

### Migration
```bash
dotnet ef migrations add <TenMigration> --project EmergencyDispatch.Infrastructure --startup-project EmergencyDispatch.API
dotnet ef database update --project EmergencyDispatch.Infrastructure --startup-project EmergencyDispatch.API
```

## Chỉ đường đường bộ (OSRM)

Backend dùng OSRM (API `/route` và `/table`) để vẽ tuyến đường trên live map, tính quãng đường, ETA và xếp hạng gợi ý xe theo đường bộ thật.
Địa chỉ máy chủ cấu hình ở `appsettings.json`:

```json
"Routing": { "OsrmBaseUrl": "https://router.project-osrm.org", "TimeoutSeconds": 5 }
```

Mặc định dùng máy chủ demo công cộng của OSRM: miễn phí nhưng có giới hạn lượt gọi và không đảm bảo ổn định. Khi demo hoặc bảo vệ, nên **tự host OSRM bằng Docker** (API giống hệt, chỉ cần đổi URL):

```bash
mkdir osrm && cd osrm
# 1. Bản đồ Việt Nam từ OpenStreetMap (~250 MB)
curl -L -o vietnam-latest.osm.pbf https://download.geofabrik.de/asia/vietnam-latest.osm.pbf
# 2. Tiền xử lý cho xe ô tô (chạy 1 lần, ~10–20 phút, cần ~4 GB RAM)
docker run -t -v "${PWD}:/data" osrm/osrm-backend osrm-extract -p /opt/car.lua /data/vietnam-latest.osm.pbf
docker run -t -v "${PWD}:/data" osrm/osrm-backend osrm-partition /data/vietnam-latest.osrm
docker run -t -v "${PWD}:/data" osrm/osrm-backend osrm-customize /data/vietnam-latest.osrm
# 3. Chạy máy chủ ở cổng 5001
docker run -d --name osrm -p 5001:5000 -v "${PWD}:/data" osrm/osrm-backend osrm-routed --algorithm mld /data/vietnam-latest.osrm
```

Sau đó đặt `"OsrmBaseUrl": "http://localhost:5001"` rồi khởi động lại backend.

Máy dev hiện đã có sẵn bản tiền xử lý ở `D:\SEP490\osrm` (bản đồ Việt Nam tải 18/11/2026, ~5,6 GB sau tiền xử lý) và container `osrm` chạy cổng 5001 với `--restart unless-stopped`; máy chủ dùng khoảng 2,5 GB RAM, mỗi lượt chỉ đường ~2 ms. Chạy lại khi máy khởi động: `docker start osrm`. Trên Windows Git Bash, đặt `MSYS_NO_PATHCONV=1` trước lệnh `docker run -v`.

**Lưu ý khi deploy Render (gói free):** backend trên Render không gọi được OSRM chạy trên máy cá nhân, và gói free không đủ RAM để chạy OSRM Việt Nam. Khi demo trên Render vẫn dùng máy chủ công cộng (hoặc thuê một VPS ≥ 4 GB RAM chạy container OSRM rồi đặt `Routing__OsrmBaseUrl`). Khi demo chạy backend trên máy local thì dùng bản tự host như trên.
Nếu máy chủ chỉ đường lỗi, backend tự chuyển sang ước lượng theo chim bay và trả `isApproximateRoute: true` / `isApproximate: true` (FE vẽ nét đứt).

## API Documentation cho Frontend & Mobile

Chi tiết toàn bộ tài liệu tích hợp API cho đội ngũ Frontend & Mobile được tổng hợp tại:
👉 **[API_DOCUMENTATION.md](file:///d:/SEP490/emergency-dispatch-backend/API_DOCUMENTATION.md)**

* **Swagger UI**: `http://localhost:5000/swagger`
* **Cơ sở dữ liệu**: Neon PostgreSQL Cloud. Khi khởi động, backend tự chạy migration (kèm danh mục loại xe / loại sự cố mặc định) và **không seed dữ liệu mẫu** (trạm, xe, tài khoản demo).
* **Tài khoản đăng nhập đầu tiên**: backend chỉ tự tạo `admin@gmail.com` / `12345678` (Admin) nếu chưa có. Trạm, xe, tổ và các tài khoản khác tạo qua giao diện Admin. Nên đổi mật khẩu tài khoản này sau khi deploy.

## License
Đồ án SEP490 — FPT University.
