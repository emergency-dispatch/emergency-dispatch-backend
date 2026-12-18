# Bàn giao Backend → Frontend & Mobile

> Cập nhật: 21/10/2026 · Backend: `emergency-dispatch-backend` (chưa commit lên `main`, sẽ push sau)
> Tài liệu API đầy đủ: [`emergency-dispatch-backend/API_DOCUMENTATION.md`](emergency-dispatch-backend/API_DOCUMENTATION.md) · Swagger: `http://localhost:5000/swagger`

File này chỉ liệt kê những việc phía **Web (React)** và **Mobile (Expo)** cần làm vì thay đổi ở backend, hoặc lỗi backend phát hiện được khi đối chiếu. Backend không sửa trực tiếp code FE/Mobile.

| Mức | Ý nghĩa |
|---|---|
| 🔴 Bắt buộc | Không sửa sẽ hiển thị sai hoặc gọi API lỗi |
| 🟡 Nên làm | API backend đã sẵn sàng, FE/Mobile chưa tích hợp |
| ⚪ Để biết | FE đang mock vì backend chưa có API — chưa cần làm gì |

---

## 1. Thay đổi phía Backend (đã xong)

### 1.1. Severity chỉ còn 4 giá trị
`Level4` và `Level5` đã **bị xóa khỏi enum và DB** (DB có CHECK constraint, không thể lưu giá trị khác).

| Giá trị JSON | Số | Ý nghĩa |
|---|---|---|
| `"Unclassified"` | 0 | **Reject** / chưa phân loại — báo khống, nấu nướng, diễn tập, hoặc AI lỗi → Operator phải xem thủ công |
| `"Level1"` | 1 | Nhẹ |
| `"Level2"` | 2 | Trung bình |
| `"Level3"` | 3 | Khẩn cấp cao nhất (tự động leo thang) |

- `PUT /api/incidents/{id}/verify` chỉ nhận `confirmedSeverity` = `Level1` / `Level2` / `Level3`. Gửi `Unclassified` sẽ bị **400**. Sự cố cần bác bỏ → gọi `PUT /api/incidents/{id}/cancel`.
- `aiClassification.severityScore` giờ chỉ là `0..3`.

### 1.2. Link API thống nhất — đã xóa link cũ
Chỉ còn tiền tố `/api/...`. Các link sau **trả 404**:

| Link cũ (đã xóa) | Link mới |
|---|---|
| `/api/v1/dispatch/...` | `/api/dispatch/...` |
| `/api/v1/traffic/...` | `/api/traffic/...` |
| `/api/RescueUnits/...` | `/api/rescue-units/...` |
| `/api/v1/escalation-rules` | `/api/escalation/rules` |
| `/api/v1/escalation-logs` | `/api/escalation/logs` |
| `/api/v1/escalation/trigger-check` | `/api/escalation/trigger-check` |

✅ Đã kiểm tra: code Web và Mobile hiện **không gọi** link cũ nào → không cần sửa gì. Khi tích hợp các module trên thì dùng link mới.

### 1.3. Mô hình Trạng thái Ùn tắc Giao thông Đa mức (TrafficJamStatus) & Thẩm định Human-in-the-loop

Hệ thống AI không còn tự động khẳng định kẹt xe bằng cờ boolean `isTrafficJam = true` chỉ dựa vào đếm số lượng xe hay phép `OR`. Thay vào đó, AI chỉ đóng vai trò cung cấp bằng chứng (`Evidence-Based`). Cờ `isTrafficJam` chỉ bằng `true` **duy nhất khi Điều phối viên (Operator/Admin) đã xác minh**.

#### Bảng trạng thái `TrafficJamStatus`:
| Giá trị JSON | Số | Ý nghĩa | Hành động hiển thị UI |
|---|---|---|---|
| `"NoEvidence"` | 0 | Chưa phát hiện dấu hiệu ùn tắc | Không hiện cảnh báo tắc đường |
| `"Suspected"` | 1 | Nghi ngờ ùn tắc (AI đồng thuận hoặc 1 AI phát hiện) | Badge cảnh báo màu vàng/cam "Nghi ngờ ùn tắc", kèm nút cho Operator xác nhận |
| `"Disputed"` | 2 | Bất đồng nhận định (1 AI báo ùn tắc, 1 AI không phát hiện) | Badge cảnh báo màu tím/xanh "AI bất đồng nhận định" kèm nút thẩm định |
| `"Confirmed"` | 3 | **Đã xác nhận kẹt xe** (Do Operator xác minh) | Badge đỏ "Ùn tắc đã xác nhận" (`isTrafficJam = true`) |
| `"Dismissed"` | 4 | **Bác bỏ** (Do Operator kiểm tra camera/hiện trường thấy thông thoáng) | Badge xám/xanh lá "Bác bỏ ùn tắc - đường thông" |
| `"Unverified"` | 5 | Chưa thể thẩm định (Lỗi AI hoặc thiếu nguồn đối chiếu) | Badge phụ xám "Chưa xác minh" |

#### Cấu trúc trường mới trong `incident.aiClassification`:
```ts
export interface AiClassificationDto {
  hazardTags: string[];
  severityScore: number;
  summary: string;
  confidenceScore: number;
  modelName: string;
  isSuccess: boolean;
  processingDurationMs: number;

  // 🚦 Các trường mới về giao thông:
  isTrafficJam: boolean;                 // Chỉ = true khi trafficJamStatus === 'Confirmed'
  trafficJamStatus: 'NoEvidence' | 'Suspected' | 'Disputed' | 'Confirmed' | 'Dismissed' | 'Unverified';
  trafficJamEvidence?: string | null;    // Bằng chứng cụ thể (ví dụ: "Cả YOLO (15 xe) và Qwen đều nhận định có ùn tắc")
  trafficJamVerifiedByUserId?: string | null; // ID Operator đã duyệt
  trafficJamVerifiedAt?: string | null;  // Thời gian Operator duyệt
  jamVehicleCount?: number;              // Số lượng xe phát hiện từ YOLO
  jamCountsByType?: Record<string, number>; // Chi tiết xe: { car: 6, motorcycle: 9, bus: 0, truck: 0 }
}
```

#### API dành cho Operator/Admin thẩm định kẹt xe:
1. **Endpoint thẩm định kẹt xe độc lập**: `PUT /api/incidents/{id}/traffic-jam-status`
   - Quyền: `Operator`, `Admin`
   - Request Body:
     ```json
     {
       "status": "Confirmed", // hoặc "Dismissed" (chấp nhận cả số nguyên 3 hoặc 4)
       "notes": "Quan sát camera giao thông thấy kẹt cứng đoạn ngã tư"
     }
     ```
2. **Endpoint thẩm định chung cùng lúc với Severity**: `PUT /api/incidents/{id}/verify`
   - Request Body bổ sung trường tùy chọn `confirmedTrafficJamStatus`:
     ```json
     {
       "confirmedSeverity": "Level2",
       "notes": "Đã điều xe cứu thương trạm 1",
       "confirmedTrafficJamStatus": "Confirmed" // hoặc "Dismissed" (tùy chọn)
     }
     ```
- ⚠️ **Cơ chế chống ghi đè khi AI hoàn thành trễ (Late AI protection)**: Nếu Operator đã thẩm định trạng thái ùn tắc, pipeline AI nền hoàn thành sau đó sẽ **tuyệt đối không ghi đè** kết quả của con người.

---

## 2. 🔴 Bắt buộc sửa

### 2.1. [Web] `Unclassified` đang bị hiển thị thành Cấp 1
**File:** `src/types/incident.ts` (dòng ~19, ~106, ~181–188, ~222)

Hiện tại:
```ts
export type SeverityLevel = 1 | 2 | 3;
export type BackendSeverityLevel = 'Unclassified' | 'Level1' | 'Level2' | 'Level3' | 'Level4' | 'Level5';

const SEVERITY_FROM_BACKEND: Record<BackendSeverityLevel, SeverityLevel> = {
  Unclassified: 1,   // ❌ sự cố Reject / AI lỗi bị hiện như "Cấp 1 - Nhẹ"
  Level1: 1, Level2: 2, Level3: 3,
  Level4: 3, Level5: 3,   // ❌ không còn tồn tại
};
// ...
severity: SEVERITY_FROM_BACKEND[dto.severity] ?? 1,
```

**Vấn đề:** Backend xếp `Unclassified` **lên đầu hàng đợi** vì cần Operator xem gấp, nhưng UI lại gắn nhãn "Cấp 1" (nhẹ nhất) → Operator dễ bỏ qua.

**Đề xuất sửa:**
```ts
export type SeverityLevel = 0 | 1 | 2 | 3;   // 0 = Reject / cần xem thủ công
export type BackendSeverityLevel = 'Unclassified' | 'Level1' | 'Level2' | 'Level3';

const SEVERITY_FROM_BACKEND: Record<BackendSeverityLevel, SeverityLevel> = {
  Unclassified: 0,
  Level1: 1,
  Level2: 2,
  Level3: 3,
};

// Khi verify chỉ cho chọn 1–3 (0 không gửi lên verify, dùng cancel)
const SEVERITY_TO_BACKEND: Record<Exclude<SeverityLevel, 0>, BackendSeverityLevel> = {
  1: 'Level1',
  2: 'Level2',
  3: 'Level3',
};

// ...
severity: SEVERITY_FROM_BACKEND[dto.severity] ?? 0,
```
Sau đó cập nhật các component hiển thị severity (badge, bộ lọc, `IncidentDetailDrawer`) để có nhãn riêng cho mức 0, ví dụ **"Chưa phân loại / Cần xác minh"**. Nếu không muốn đổi type, ít nhất thêm cờ `needsManualReview: dto.severity === 'Unclassified'` thay vì quy về 1.

### 2.2. [Web] Xóa case `Level4` / `Level5`
**File:** `src/components/citizen/CitizenReportsModal.tsx` (dòng ~140–141)
```ts
case 'Level5':   // ❌ xóa
case 'Level4':   // ❌ xóa
case 'Level3':
```
Đồng thời nên thêm case `'Unclassified'` (hiện đang rơi vào `default`).

---

## 3. 🟡 API đã sẵn sàng — chưa tích hợp

### 3.1. [Mobile + Web Citizen] Đường di chuyển xe cứu hộ cho Người dân
API: `GET /api/dispatch/tracking/incident/{incidentId}` (công khai, không cần token).
Trả về vị trí xe, **`routeTrajectory`** (mảng điểm để vẽ polyline), `distanceKm`, `estimatedArrivalMinutes`, các mốc thời gian. Chưa có xe → `dispatchStatus: "PendingDispatch"`.

Mobile — thêm vào `src/api/endpoints.ts`:
```ts
DISPATCH: {
  TRACKING: (incidentId: string) => `/dispatch/tracking/incident/${incidentId}`,
},
```
Type:
```ts
export interface RoutePoint { latitude: number; longitude: number; }

export interface CitizenTracking {
  incidentId: string;
  incidentTitle: string;
  incidentAddress: string;
  incidentLat: number;
  incidentLng: number;
  incidentStatus: string;
  incidentSeverity: 'Unclassified' | 'Level1' | 'Level2' | 'Level3';
  rescueUnitId?: string;
  plateNumber?: string;
  unitTypeName?: string;
  stationName?: string;
  stationPhoneNumber?: string;
  vehicleLat?: number;
  vehicleLng?: number;
  lastLocationUpdateAt?: string;
  routeTrajectory: RoutePoint[];
  distanceKm: number;
  estimatedArrivalMinutes: number;
  dispatchStatus: 'PendingDispatch' | 'Dispatched' | 'Accepted' | 'EnRoute' | 'OnScene' | 'Completed' | 'Cancelled';
  dispatchedAt?: string;
  acceptedAt?: string;
  arrivedAt?: string;
  completedAt?: string;
  notes?: string;
}
```
Cách dùng: gọi API 1 lần để vẽ lộ trình → sau đó nghe SignalR (mục 3.3) để di chuyển marker xe realtime → gọi lại API khi nhận `ReceiveAssignmentStatus` hoặc mỗi 15–30 giây để cập nhật lộ trình/ETA.

### 3.2. [Mobile] Gửi SOS thật (hiện đang giả lập)
`HomeScreen.tsx` / `MediaReportModal.tsx` đang dùng `setTimeout` và địa chỉ GPS cố định, chưa gọi API. Mobile đã có `media.service.ts` (upload) nhưng **chưa có incident service**.

```ts
// src/services/incident.service.ts
import { apiService } from '../api/client';   // giống media.service.ts
import { Endpoints } from '../api/endpoints';

export interface CreateIncidentPayload {
  title?: string;
  description: string;
  latitude: number;
  longitude: number;
  locationAddress: string;
  reporterName?: string;
  reporterPhone?: string;
  mediaUrls?: string[];
}

export const incidentService = {
  create: (payload: CreateIncidentPayload) =>
    apiService.post(Endpoints.INCIDENTS.BASE, payload),       // trả về ngay, status = AiProcessing
  getById: (id: string) => apiService.get(Endpoints.INCIDENTS.BY_ID(id)),
  cancel: (id: string, reason?: string) =>
    apiService.put(Endpoints.INCIDENTS.CANCEL(id), { reason }),
};
```
Luồng: lấy GPS thật (`expo-location`) → upload ảnh (`/media/upload`) → `POST /incidents` với `mediaUrls` → lưu `incidentId` → mở màn theo dõi (mục 3.1). Kết quả AI đến sau qua SignalR hoặc gọi lại `GET /incidents/{id}`.

### 3.3. [Web + Mobile] Kết nối SignalR (chưa có client nào)
Backend đã bắn đủ sự kiện realtime nhưng Web/Mobile chưa cài `@microsoft/signalr`.

```bash
npm install @microsoft/signalr
```
```ts
import * as signalR from '@microsoft/signalr';

const BASE = 'http://localhost:5000'; // Android emulator: http://10.0.2.2:5000

export function createHub(path: '/hubs/incidents' | '/hubs/tracking', getToken: () => string | null) {
  return new signalR.HubConnectionBuilder()
    .withUrl(`${BASE}${path}`, { accessTokenFactory: () => getToken() ?? '' })
    .withAutomaticReconnect()
    .build();
}

// Operator dashboard
const incidents = createHub('/hubs/incidents', getAccessToken);
incidents.on('ReceiveNewIncident', (incident) => { /* thêm vào hàng đợi */ });
incidents.on('ReceiveIncidentUpdate', (incident) => { /* cập nhật severity AI, trạng thái */ });
incidents.on('ReceiveJobAssigned', (assignment) => { /* ... */ });
incidents.on('ReceiveAssignmentStatus', (assignment) => { /* ... */ });
incidents.on('ReceiveTrafficHotspot', (hotspot) => { /* ... */ });
incidents.on('ReceiveEscalationAlert', (alert) => { /* còi + popup đỏ */ });
await incidents.start();

// Citizen theo dõi xe (không bắt buộc đăng nhập)
const tracking = createHub('/hubs/tracking', getAccessToken);
tracking.on('ReceiveRescueUnitLocation', (p) => {
  // p = { rescueUnitId, incidentId, latitude, longitude, headingDegrees, speedKmh, timestampUtc }
});
await tracking.start();
await tracking.invoke('SubscribeIncident', incidentId);

// Staff gửi GPS mỗi 3–5 giây (chỉ RescueStaff/Admin)
await tracking.invoke('UpdateLocation', {
  rescueUnitId, incidentId, latitude, longitude, headingDegrees, speedKmh,
});
```
Danh sách đầy đủ sự kiện và nhóm nhận: `API_DOCUMENTATION.md` → Phân hệ 9.

### 3.4. [Web Operator / Staff] Các module đang dùng mock nhưng backend đã có API

| Màn hình (Web) | Đang dùng | API thật |
|---|---|---|
| Live Map / DispatchPanel | `liveMapMock`, `DispatchContext` | `GET /api/dispatch/recommend`, `POST /api/dispatch/assign`, `GET /api/rescue-units`, `GET /api/traffic/active` |
| Staff Portal — nhiệm vụ | `staffMock` | `GET /api/dispatch/my-assignments`, `PUT /api/dispatch/assignments/{id}/status`, `POST /api/dispatch/assignments/{id}/resolve` |
| Admin — Trạm | `stationAdminService` (mock) | `/api/stations` (CRUD) |
| Admin — Xe | `vehicleAdminService` (mock) | `/api/rescue-units` (CRUD + `/status`, `/location`) |
| Admin — Tài khoản | `accountAdminService` (mock) | `GET/POST /api/users`, `PUT/DELETE /api/users/{id}` |
| Admin — Leo thang | `adminSettingsService` (mock) | `/api/escalation/rules`, `/api/escalation/logs` |
| Admin — Tổng quan | `overviewAdminService` (mock) | `GET /api/dashboard/stats` |

Body / query chi tiết: xem `API_DOCUMENTATION.md` Phân hệ 5, 6, 7, 10, 11, 12, 13.

---

## 4. ⚪ Để biết — backend chưa có, FE cứ giữ mock

| Tính năng FE | File FE | Ghi chú backend |
|---|---|---|
| **Tổ làm việc dạng thực thể** (id, tên, xe phụ trách, thành viên, tổ trưởng) | `services/stationTeamService.ts`, `types/stationTeam.ts` | Backend hiện chỉ lưu **tên tổ** dạng text cho từng nhân viên (`PUT /api/users/{id}/assign-station-team`, `GET /api/users/my-team`). Chưa có `StationTeam` (vehicleId, crewRole, tổ trưởng). Backend sẽ làm entity riêng — khi xong sẽ cập nhật file này kèm contract. |
| Khóa sự cố khi Operator đang xử lý (`lockedByOperatorId`, `lockExpiresAt`) | `types/incident.ts`, `IncidentDetailDrawer.tsx` | `IncidentResponseDto` chưa có các field này → luôn `undefined`. |
| Thông báo cho Staff (danh sách, đã đọc) | — | Chưa có `GET /api/notifications`. Hiện chỉ nhận realtime qua `ReceiveJobAssigned`. |
| Đóng hồ sơ sự cố / Audit trail / Báo cáo của tôi | `AuditTrailPage`, `CitizenReportsModal` | Chưa có `/incidents/{id}/close`, `/incidents/{id}/audit-trail`, `/incidents/my-reports`. |

---

## 5. Đối chiếu với SRS (Report3) — Web đang làm sai hoặc ngoài phạm vi

> Nguồn đối chiếu: `Report3_Software Requirement Specification.md` (bản 29/09) và repo `emergency-dispatch-frontend` tại commit `ec36793`.

### 5.1. 🔴 Làm sai so với SRS

| # | Vấn đề | Vị trí | SRS nói gì | Đề xuất |
|---|---|---|---|---|
| 1 | **Bỏ hẳn Level 0**: comment ghi *"Cấp 1–3, không có Cấp 0. AI không phân loại được → Cấp 1 + % tin cậy thấp"* | `types/incident.ts:18-19`, `:182`, `:222` | FR-OP-02, FR-SYS-01: Level 0 (Reject / cần xác minh) được xếp **ngang Level 3 ở đầu hàng đợi**, có banner `[⚠️ LEVEL 0 - AI REJECTED: VERIFICATION REQUIRED]`; **cấm hạ ưu tiên** Level 0 | Thêm mức 0 vào `SeverityLevel` (xem mục 2.1), có badge/banner riêng |
| 2 | **Không có tag `fire` thì mặc định là Tai nạn** | `types/incident.ts:220` → `category: hazardTags.includes('fire') ? 'fire' : 'accident'` | FR-SYS-01: EventType = `FireExplosion` / `TrafficAccident` / `None` | Sự cố AI lỗi (tags `Unclassified`) bị coi là tai nạn → gợi ý nhầm xe cứu thương. Thêm loại `'unknown'` và bắt Operator chọn khi duyệt. Backend sẽ bổ sung trường `eventType` (xem 5.4) |
| 3 | **Đếm ngược 120 giây** để đội cứu hộ Chấp nhận / Từ chối, quá hạn tự trả xe | `data/dispatchConfig.ts:4-5`, `context/DispatchContext.tsx:27,117-161,417-457`, `types/vehicle.ts` (`awaiting_ack`, `ackDeadline`), `types/incident.ts:31` (`kind: 'timeout'`) | Change log SRS 26/09/2026: **"Removed … 120s dispatch countdown (FR-OP-04, FR-RS-01, BR-21)"** | Gỡ timeout tự động; chỉ giữ Chấp nhận / Từ chối kèm lý do (BR-22) |
| 4 | **Bàn giao bằng QR** trong báo cáo kết thúc ca | `components/staff/StaffQrHandover.tsx`, import tại `StaffClosureReportModal.tsx:22` | Change log 26/09: **"Removed … FR-RS-04 (QR handover)"** | Gỡ khỏi `StaffClosureReportModal` |
| 5 | **Leo thang chỉ xét Cấp 3** | `utils/escalation.ts:22` → `if (incident.severity !== 3) return false;` | FR-SYS-02: quét `SeverityScore IN (0, 3)` | Thêm Level 0 (sau khi sửa #1) |
| 6 | Vẫn còn **thang cũ 0–5** (`IncidentSeverity`) cho Staff portal và Admin escalation | `types/incident.ts:3-5`, `types/dashboard.ts` | Thang chuẩn 0–3 | Gộp về một kiểu duy nhất |
| 7 | **Báo cáo kết thúc ca không có validation**: xóa hết ảnh vẫn nộp được; ảnh, số nạn nhân (`2`), tóm tắt, nơi bàn giao **được điền sẵn dữ liệu mẫu**; `teamLeader` viết cứng `'Nguyễn Văn An'`; thiếu chữ ký thì tự gán `'SIGNED-DIGITALLY'` | `StaffClosureReportModal.tsx:46-130` | FR-RS-03 / BR-25: bắt buộc ≥ 1 ảnh (MSG42), số nạn nhân ≥ 0, tóm tắt 10–1000 ký tự | Bỏ giá trị mặc định, chặn nộp khi thiếu ảnh hoặc tóm tắt < 10 ký tự, lấy tổ trưởng từ tài khoản đăng nhập. Backend `resolve` cũng đang yêu cầu `resolutionSummary` tối thiểu 10 ký tự |

> ⚠️ SRS **tự mâu thuẫn** về ngưỡng leo thang: FR-SYS-02 ghi **5 phút** (đêm 2.5 phút, BR-19), còn BR-17 ghi **3 phút** cho Level 3 (MSG46 cũng ghi 3 phút). Web đang dùng 5 / 2.5 phút, backend mặc định 3 phút. **Nhóm cần chốt một con số** và sửa lại SRS.

### 5.2. 🟠 Logic nghiệp vụ đang chạy ở client (phải chuyển về backend)
Các phần dưới đây là **nguồn sự thật nằm trong trình duyệt** — mỗi Operator mở tab sẽ tính ra kết quả riêng, không đồng bộ và không ghi nhận được cho nghiên cứu RQ2/RQ3. Giữ được để demo UI, nhưng khi tích hợp phải lấy kết quả từ API:

| Logic | File FE | API backend thay thế |
|---|---|---|
| Thuật toán gợi ý xe (Nearest / Load-Aware, mở rộng bán kính) | `utils/dispatch.ts` | `GET /api/dispatch/recommend` |
| Phát hiện leo thang | `utils/escalation.ts` | SignalR `ReceiveEscalationAlert` |
| Vòng đời xe, hồi sức 5 phút | `context/DispatchContext.tsx` | `ReceiveAssignmentStatus`, `GET /api/rescue-units` |

### 5.3. 🟡 Ngoài phạm vi SRS — cần nhóm xác nhận trước khi làm tiếp

| Tính năng | File chính | Quy mô | Ghi chú |
|---|---|---|---|
| **Xếp ca trực / Lịch ca / Xin nghỉ / Đổi ca / Sao chép tuần / Tăng ca / Check-in-out** | `pages/admin/ShiftsPage.tsx`, `services/admin/shiftService.ts`, `components/staff/schedule/*` (8 file), `types/shift.ts`, `data/admin/shiftSeed.ts` | **~4.400 dòng** | SRS không có FR nào cho quản lý ca. Backend chưa có và chưa có kế hoạch làm |
| Chữ ký điện tử khi kết thúc ca | `components/staff/StaffSignaturePad.tsx` | ~150 dòng | Không có trong FR-RS-03 |
| Khóa / mở khóa tài khoản Citizen bởi Admin | `pages/admin/CitizensPage.tsx`, `services/admin/citizenAdminService.ts` | ~250 dòng | Không có FR tương ứng (SRS chỉ có chặn số spam ở FR-OP-03) |
| "Operator phụ trách trạm" (`headOperatorId`) — Operator quản lý trạm | `types/adminFleet.ts:31-32`, `types/stationTeam.ts` | — | SRS chỉ nhắc *Station Commander* là người **nhận cảnh báo leo thang**, không phải vai trò quản lý trạm |
| Tổ làm việc có tổ trưởng / vai trò kíp / xe phụ trách | `services/stationTeamService.ts` | ~1.100 dòng (commit `ec36793`) | Có trong yêu cầu nhóm ("Operator thêm staff vào trạm và Tổ làm việc") nhưng **SRS chưa mô tả**. Cần chốt thiết kế với backend trước khi làm tiếp (xem mục 4) |

### 5.4. Lệch tên gọi Web ↔ Backend (cần thống nhất khi tích hợp)
Các `TODO(backend)` trong Web đang ghi **tên API tự đặt** không khớp backend:

| Web dự kiến | Backend thực tế |
|---|---|
| `/api/Vehicles`, `PATCH /api/Vehicles/{id}/status` | `/api/rescue-units`, `PUT /api/rescue-units/{id}/status` |
| `GET /api/Users?roles=Operator,RescueStaff` | `GET /api/users?role=` (lọc **1** role mỗi lần) |
| `/api/Settings/escalation`, `/api/Settings/dispatch` | Chưa có — hiện chỉ có `/api/escalation/rules` |
| `/api/AuditTrail` | Chưa có |
| `/api/Citizens`, `/api/BlockedPhoneNumbers`, `/api/Shifts` | Chưa có |

**Trạng thái xe** — Web và backend dùng hai bộ khác nhau:

| Web (`types/vehicle.ts`, `adminFleet.ts`) | Backend `RescueUnitStatus` |
|---|---|
| `available` | `Available` |
| `awaiting_ack` | *(bỏ — xem 5.1 #3)*, tương ứng assignment `Dispatched` |
| `accepted`, `en_route` | `Dispatched` (chi tiết nằm ở assignment: `Accepted`, `EnRoute`) |
| `on_scene` | `OnScene` |
| `recovering` | *(chưa có — backend sẽ bổ sung CoolDown)* |
| `maintenance` | `Maintenance` |
| `out_of_service` | *(chưa có)* |

**Loại xe**: Web có 4 loại (`ambulance`, `fire_truck`, `police`, `rescue`), backend có 6 (`Ambulance`, `FireTruck`, `LadderTruck`, `RescueBoat`, `HeavyRescueVehicle`, `PolicePatrol`). Đề xuất map `rescue` ↔ `HeavyRescueVehicle`, `police` ↔ `PolicePatrol`, và hiển thị thêm `LadderTruck`, `RescueBoat`.


---

## 6. Cập nhật đợt 2 (21/10/2026) — Backend sửa theo SRS, FE/Mobile cần làm gì

> ⚠️ **Trạng thái:** code backend đợt này **chưa commit** và **chưa áp migration lên Neon**. Còn 3 migration chờ chạy: `Reconcile_Legacy_Schema_And_Dispatch_Fields`, `Recreate_Completion_Report_History_Notifications`, `Security_PII`. Trước khi backend chạy `dotnet ef database update`, đừng test các API ở mục này. Khi đã áp xong, backend sẽ báo lại.
>
> Mọi lỗi giờ có thêm trường **`errorCode`** trong response: `CONFLICT` (HTTP 409), `FORBIDDEN` (403), `NOT_FOUND` (404), `TOO_MANY_REQUESTS` (429). FE nên dựa vào `errorCode` hoặc HTTP status, **không** dò chuỗi `message`.

### 6.1. 🔴 Thay đổi phá vỡ tương thích (breaking) — bắt buộc sửa

| # | Thay đổi backend | Ảnh hưởng & việc FE/Mobile cần làm |
|---|---|---|
| 1 | `GET /api/incidents` và `GET /api/incidents/queue` **chỉ cho `Operator`, `Admin`** (trước đây công khai, lộ số điện thoại và hồ sơ y tế) | Web `services/incidentService.ts` → `getIncidents()` đang ghi chú "hỗ trợ Citizen xem lịch sử": gọi bằng tài khoản Citizen giờ sẽ nhận **403**. Lịch sử của Citizen sẽ dùng `GET /api/incidents/my-reports` (backend đang làm, xem 6.5) |
| 2 | `GET /api/incidents/{id}`: phải đăng nhập; Citizen chỉ xem được sự cố của chính mình (403 nếu không phải) | Gửi token khi gọi |
| 3 | `PUT /api/incidents/{id}/verify` **chỉ `Operator`, `Admin`** | Không ảnh hưởng nếu chỉ dùng ở dashboard Operator |
| 4 | `PUT /api/incidents/{id}/cancel` **bắt buộc đăng nhập** (`Citizen` chỉ hủy được sự cố của mình, `Operator`, `Admin`). Citizen **không hủy được khi xe đã điều động** (`Dispatched`, `InProgress` hoặc còn xe đang chạy) → 400 kèm MSG20 | Web/Mobile Citizen: ẩn/khóa nút Hủy từ `Dispatched` trở đi và hiện: *"Đội cứu hộ đang trên đường tới… vui lòng liên hệ 114/115"*. Khách vãng lai không hủy được nữa |
| 5 | **SignalR `/hubs/incidents` và `/hubs/tracking` bắt buộc token.** `SubscribeIncident(incidentId)` chỉ cho người báo (Citizen chủ sự cố), Operator/Admin, và RescueStaff của trạm có xe được giao; người khác → `HubException` | Luôn truyền `accessTokenFactory`. **Khách vãng lai không theo dõi realtime được nữa** (quyết định của nhóm: theo dõi bắt buộc đăng nhập) |
| 6 | `GET /api/dispatch/tracking/incident/{id}` và `GET /api/dispatch/assignments/incident/{id}` **bỏ công khai**: bắt buộc đăng nhập và có quyền như mục 5 (403 nếu không) | Sửa ghi chú "công khai, không cần token" ở mục 3.1 / 5.9: phải gửi token |
| 7 | **Che số điện thoại:** `reporterPhone`, `reporterMedicalProfile.phoneNumber` và SĐT trong `iceContacts` giờ trả dạng `098***456`, **trừ khi người xem chính là người báo** | Web: nút "Hiện số" trong `IncidentDetailDrawer.tsx` gọi API thật `POST /api/incidents/{id}/reveal-phone` (Operator/Admin/RescueStaff đang làm nhiệm vụ) → `{ incidentId, phoneNumber }`. **Bỏ** `incidentService.logPhoneReveal()` mock, vì backend tự ghi Audit Trail mỗi lần gọi |
| 8 | **Mô tả SOS tối đa 200 ký tự** (FR-CIT-02; trước là 2000) | Web `SosModal.tsx`, Mobile `MediaReportModal.tsx`: giới hạn ô nhập 200 ký tự, có bộ đếm |
| 9 | **Chống spam SOS** (BR-CIT-01): mỗi tài khoản / mỗi SĐT tối đa 1 sự cố đang hoạt động trong 3 phút → **429** `TOO_MANY_REQUESTS`. Thêm giới hạn 5 SOS/phút/IP và 10 lần login/phút/IP (429) | Hiện thông báo từ `message`, kèm gợi ý gọi 114/115. Đừng tự động retry |
| 10 | **SĐT bị chặn gửi SOS** → **403** `FORBIDDEN` | Hiện `message`, gợi ý gọi trực tiếp 114/115 |
| 11 | **Ghi đè mức độ AI phải có lý do:** khi `confirmedSeverity` khác mức AI đề xuất, `operatorNotes` bắt buộc ≥ 5 ký tự (BR-03 / MSG25) → nếu thiếu: 400 | Web `IncidentDetailDrawer.tsx` đã có `overrideReason`: gửi nó vào trường `operatorNotes` của body `verify` |
| 12 | `POST /api/dispatch/assign` **trả về MẢNG** `DispatchAssignmentResponseDto[]` (trước là 1 object). Body mới: `{ incidentId, rescueUnitIds: [..], algorithm?, allowExtraUnits?, notes? }`. `rescueUnitId` đơn vẫn nhận để tương thích | Đọc `data` là mảng. Các quy tắc: sự cố **phải xác minh xong** (Level 1–3) mới được điều xe; Level 3 tối đa 5 xe, Level 1–2 tối đa 1 xe (muốn thêm: `allowExtraUnits: true` + `notes` ≥ 5 ký tự); xe vừa bị Operator khác giao → **409** (MSG32): tải lại danh sách gợi ý. Nên gửi `algorithm` (`NearestAvailable`/`LoadAware`) để lưu dữ liệu RQ2 |
| 13 | **Thứ tự trạng thái nhiệm vụ bắt buộc** (BR-24): `Dispatched → Accepted → EnRoute → OnScene`; nhảy cóc/lùi → 400. `PUT …/status` **không** nhận `Completed` (dùng `resolve`) và **không** nhận `Rejected` (dùng `reject`). RescueStaff chỉ cập nhật được xe của trạm mình (403); `Cancelled` chỉ Operator/Admin | Web Staff (`StaffStatusStepper.tsx`), Mobile (`MissionStepper.tsx`): chỉ cho bấm nút kế tiếp, không cho nhảy thẳng tới OnScene |
| 14 | **`POST …/assignments/{id}/resolve` đổi body** (FR-RS-03, BR-25): `evidenceMediaUrls` **bắt buộc ≥ 1 ảnh** (MSG42), `victimsAssistedCount` **bắt buộc ≥ 0**, thêm `equipmentUsed: string[]`, `handoverEntity`, `handoverContactName`, `handoverContactPhone`, `handoverNotes`. RescueStaff chỉ nghiệm thu được khi đã `OnScene` | Web `StaffClosureReportModal.tsx` (xem 5.1 #7): upload ảnh qua `/api/media/upload` rồi gửi URL; bỏ dữ liệu mẫu. Map `casualtiesTreated` → `victimsAssistedCount`, `resourcesUsed` → `equipmentUsed` (dạng chuỗi "Bột chữa cháy ABC x4"), `handoverEntity`/`ContactName`/`ContactPhone` giữ nguyên tên. **Bỏ** `handoverQrData` và `signatureDataUrl` (backend không nhận) |
| 15 | **Sự cố nhiều xe chỉ đóng khi mọi xe đã `resolve`** (BR-14). Xe nghiệm thu xong sẽ chuyển `CoolDown` 5 phút (BR-27) rồi tự về `Available` | Message trả về cho biết còn bao nhiêu xe. Ở web, `DispatchContext.tsx` không tự đếm ngược "hồi sức" nữa, chỉ đọc `status` từ API/SignalR |
| 16 | **Enum mới:** `RescueUnitStatus` thêm `CoolDown`, `OutOfService`; `DispatchAssignmentStatus` thêm `Rejected` | Thêm vào type FE/Mobile. Bảng map trạng thái xe ở 5.4: `recovering` ↔ `CoolDown`, `out_of_service` ↔ `OutOfService` |

### 6.2. 🟡 API mới / trường mới backend đã có — FE/Mobile tích hợp

**a) Khóa mềm sự cố 2 phút** (FR-OP-02, BR-15) — thay mock `incidentService.lock()`/`unlock()` của Web:

| Method | Endpoint | Ghi chú |
|---|---|---|
| PUT | `/api/incidents/{id}/lock` | Operator/Admin. Giữ hoặc gia hạn khóa 2 phút → `{ incidentId, lockedByOperatorId, lockedByOperatorName, lockExpiresAt }`. Người khác đang giữ → **409**. Gọi lại khoảng mỗi 60s khi vẫn đang mở sự cố |
| DELETE | `/api/incidents/{id}/lock` | Nhả khóa khi đóng drawer. Admin thêm `?force=true` để nhả khóa của người khác |

`IncidentResponseDto` giờ có thật `lockedByOperatorId`, `lockedByOperatorName`, `lockExpiresAt` (null nếu khóa đã hết hạn), đúng tên FE đang chờ. `verify` / `cancel` / `assign` khi người khác giữ khóa → 409.

**b) Từ chối nhiệm vụ** (FR-RS-01, BR-22) — Web `StaffMissionAlertModal.tsx`, Mobile `EmergencyAlertModal.tsx`:
```http
POST /api/dispatch/assignments/{id}/reject
{ "reason": "VehicleBreakdown", "notes": "Hết bình ắc quy" }
```
`reason`: `VehicleBreakdown` (xe sẽ tự chuyển `Maintenance`), `AlreadyOnMission`, `TooFar`, `MedicalLeave`, `NoResponse`, `Other` (với `Other`, `notes` bắt buộc ≥ 5 ký tự). Được từ chối khi đang `Dispatched`, `Accepted` hoặc `EnRoute`. Nếu không còn xe nào khác đang xử lý, sự cố quay về `Verified` để Operator giao xe thay thế. Operator nhận qua `ReceiveAssignmentStatus` (`status: "Rejected"`, `rejectionReason`, `rejectionNotes`).

**c) Gợi ý xe (`GET /api/dispatch/recommend`) đã tính theo đúng SRS:**
- Load-Aware: `Cost = 0.5·D/R + 0.3·tải trạm + 0.2·nhiệm vụ trạm` (cost thấp xếp trước), giống `utils/dispatch.ts`.
- Bán kính tự mở rộng 10 → 15 → 22.5 → 30 km; sự cố `Escalated` thì ×2.
- Chỉ gợi ý xe `Available` đúng loại.
- `maxDistanceKm` giờ là tùy chọn: bỏ trống để backend tự mở rộng bán kính.
- Response thêm: `cost`, `stationLoad`, `stationActiveMissions`, `searchRadiusKm`, `radiusExpanded`; `score = (1 − cost) × 100`.

→ Web có thể **bỏ `utils/dispatch.ts`** và hiển thị trực tiếp kết quả API.

**d) Phân công (`DispatchAssignmentResponseDto`) có thêm:** `enRouteAt`, `dispatchAlgorithm`, `distanceKm`, `estimatedArrivalMinutes`, `assignedByUserId`, `rejectionReason`, `rejectionNotes`, `rejectedAt`, `completionReport { actionsSummary, victimsAssistedCount, equipmentUsed[], evidenceMediaUrls[], handover…, submittedAt }`.

**e) Tracking nhiều xe** (FR-CIT-03): `GET /api/dispatch/tracking/incident/{id}` thêm `units[]`. Mỗi phần tử gồm `assignmentId`, `rescueUnitId`, `plateNumber`, `unitTypeName`, `stationName`, `vehicleLat/Lng`, `routeTrajectory[]`, `distanceKm`, `estimatedArrivalMinutes`, `dispatchStatus` và các mốc thời gian. Các trường đơn cũ vẫn giữ (là xe đầu tiên). Level 3 nên vẽ **tất cả** xe trong `units`. Sửa type `CitizenTracking` ở mục 3.1.

**f) AI trả về nhánh sự kiện:** `aiClassification.eventType` (`FireExplosion` / `TrafficAccident` / `None`), `incidentType` (`fire`/`accident`/`none`), `isTrafficJam`. → Web `types/incident.ts:220`: dùng `eventType` thay cho việc đoán từ `hazardTags` (xem 5.1 #2); `None` → bắt Operator chọn nhánh.

**g) Hàng đợi** `GET /api/incidents/queue` (FR-OP-02):
- Level 0 và Level 3 **cùng nhóm cao nhất, FIFO**, rồi Level 2, rồi Level 1.
- Hàng đợi giờ có cả sự cố `AiProcessing` và sự cố `Escalated` chưa được duyệt.

→ Web đừng sắp xếp lại phía client.

**h) Settings** (thay mock `adminSettingsService.ts`, đúng hình dạng FE):

| Method | Endpoint | Quyền |
|---|---|---|
| GET / PUT | `/api/settings/escalation` → `{ dayThresholdMinutes, nightThresholdMinutes, nightStart, nightEnd, radiusMultiplier, maxRadiusKm }` | GET: Admin, Operator · PUT: Admin |
| GET / PUT | `/api/settings/dispatch` → `{ weights: { distance, stationLoad, activeMissions }, radiusStepsKm[], recoveryMinutes }` | như trên |
| GET | `/api/settings/defaults` → `{ escalation, dispatch }` | Admin, Operator |

GET trả `{ values, updatedAt, updatedByName }` (null = đang dùng mặc định). PUT kiểm tra giống `validateEscalationSettings` / `validateDispatchSettings` của FE; lỗi trả 400 kèm `errors[]`. **Đã bỏ `crewAckTimeoutSeconds`** (SRS bỏ đếm ngược 120s). Mặc định: ngày 5 phút, đêm 22:00–06:00 là 2.5 phút. Leo thang giờ quét **Level 0 và Level 3**.

**i) Chặn số spam** (FR-OP-03, BR-05) — thay mock `blockedNumberService.ts` và `incidentService.blockReporterPhone()`:

| Method | Endpoint | Quyền | Body |
|---|---|---|---|
| POST | `/api/incidents/{id}/block-reporter` | Operator, Admin | `{ duration, reason }` (reason ≥ 5 ký tự). Số đang bị chặn → 409 |
| GET | `/api/blocked-numbers?status=&search=&pageIndex=&pageSize=` | Admin, Operator | `status`: `Active` / `Expired` / `Removed` |
| POST | `/api/blocked-numbers/{id}/unblock` | Admin | `{ reason }` (≥ 5 ký tự) |
| POST | `/api/blocked-numbers/{id}/extend` | Admin | `{ duration, reason }`, tính lại từ thời điểm hiện tại |

Map `duration` giữa FE (`BlockDuration`) và backend: `'7d'` ↔ `SevenDays`, `'30d'` ↔ `ThirtyDays`, `'1y'` ↔ `OneYear`, `'permanent'` ↔ `Permanent`. Item trả về: `{ id, maskedPhone, duration, status, blockedAt, expiresAt, reason, incidentId, blockedByName, lastExtendedAt, removedAt, removedByName, removeReason }`, khớp `BlockedNumberListItem` của FE (status viết hoa chữ đầu).

**j) Khóa tài khoản:**
- **Đăng nhập sai 5 lần → khóa 15 phút** (MSG07): `POST /api/auth/login` trả 401 kèm message báo số phút còn lại.
- Admin khóa thủ công: `POST /api/users/{id}/lock` `{ reason }` (≥ 5 ký tự; thu hồi mọi phiên đăng nhập) và `POST /api/users/{id}/unlock`.
- `UserResponseDto` thêm `lockReason`, `lockedAt`, `lockoutEndUtc`.
- Map sang `AccountLock` của Web (`types/internalAccount.ts`):
  - `status === 'Suspended'` → `{ kind: 'admin', reason: lockReason, lockedAt }`
  - `lockoutEndUtc != null` → `{ kind: 'failed_login', until: lockoutEndUtc }`
  - còn lại → `{ kind: 'none' }`

**k) Phân quyền tài khoản:** Operator chỉ được tạo / sửa / gán trạm cho tài khoản **RescueStaff** (403 với role khác). Chỉ Admin tạo được Operator/Admin. Khớp ghi chú của FE "Admin không tạo được Admin khác"; nếu nhóm muốn Admin cũng không tạo được Admin thì báo backend.

### 6.3. 🔴 Lỗi mới tìm thấy ở Web (ngoài mục 5)

| # | Vị trí | Lỗi | Sửa |
|---|---|---|---|
| W1 | `services/apiClient.ts` → `getApiErrorMessage()` | Mọi lỗi **401** đều hiện "Email hoặc mật khẩu không chính xác.", kể cả khi token hết hạn ở các API khác | Chỉ dùng câu đó cho `/Auth/login`; ưu tiên `data.message` (đã có), API khác thì hiện "Phiên đăng nhập đã hết hạn" |
| W2 | `services/incidentService.ts:76` | Comment ghi *"Backend nhận thẳng một JSON string làm lý do"* nhưng code đã gửi `{ reason }` (đúng) | Sửa comment cho khỏi gây nhầm |
| W3 | `context/DispatchContext.tsx`, `utils/escalation.ts`, `utils/dispatch.ts` | Logic điều phối / leo thang / hồi sức chạy ở client (xem 5.2) | Backend đã làm đủ ở 6.1–6.2: chuyển sang dùng API + SignalR |

### 6.4. 🔴 Lỗi mới tìm thấy ở Mobile

| # | Vị trí | Lỗi | Sửa |
|---|---|---|---|
| M1 | `src/store/useAppStore.ts:9-12` (`mapBackendUser`) | `Operator` và `Admin` bị map thành `'staff'`, nên vào giao diện đội cứu hộ. SRS: mobile chỉ dành cho **Citizen** và **RescueStaff**. Operator vào màn Staff sẽ gọi các API staff và nhận 403 vì không thuộc trạm | Chỉ `RescueStaff` → `'staff'`; `Operator`/`Admin` hiện thông báo "Vui lòng dùng Web Command Center" rồi đăng xuất |
| M2 | `src/store/useAppStore.ts:21-22` | `teamName` lấy nhầm `stationName`; `staffId` giả (`ST-${role}`, `'ST-115'`) | Gọi `GET /api/users/my-team` sau khi đăng nhập: `myTeamName`, `stationName`, `stationVehicles` |
| M3 | `src/store/useAppStore.ts:100-106` (`switchDemoRole`) | Tạo token giả `demo-token-*`, nên mọi API trả 401 rồi interceptor cố refresh | Chỉ bật khi `__DEV__`, ẩn hẳn ở bản build thật |
| M4 | Hồ sơ y tế: `types/user.ts:221`, `ProfileEditModal.tsx`, `IceContactCard.tsx` | Danh bạ ICE chỉ có **1 liên hệ chính** qua các trường `emergencyContact*` của `/users/me`; chưa dùng API danh bạ nhiều người | Dùng `GET/POST /api/users/ice-contacts`, `PUT/DELETE /api/users/ice-contacts/{contactId}` (`{ name, phoneNumber, relationship, isPrimary }`) |
| M5 | `src/api/endpoints.ts` | Thiếu toàn bộ nhóm `DISPATCH` (staff), `TRAFFIC`, `RESCUE_UNITS` | Bổ sung theo bảng 6.6 |
| M6 | Màn Staff (`StaffDashboardScreen`, `IncidentOverviewScreen`, `MissionStepper`) | Toàn bộ là dữ liệu mẫu, chưa gọi API | Tích hợp `my-assignments`, `…/status`, `…/reject`, `…/resolve`, `PUT /api/rescue-units/{id}/location` hoặc SignalR `UpdateLocation` (chỉ gửi được vị trí xe của trạm mình) |

### 6.5. ⚪ Backend đang làm — FE cứ giữ mock, sẽ báo contract khi xong

| Hạng mục | Endpoint dự kiến |
|---|---|
| Tổ làm việc (`StationTeam`: tên, xe phụ trách, thành viên + `crewRole`, tối đa 1 tổ trưởng, 2–6 người) — khớp `types/stationTeam.ts` | `GET/POST /api/stations/{stationId}/teams`, `PUT/DELETE /api/stations/{stationId}/teams/{teamId}` |
| Lịch sử báo cáo của Citizen (FR-CIT-05) | `GET /api/incidents/my-reports?status=All\|Completed\|Cancelled` |
| Audit Trail | `GET /api/incidents/{id}/audit-trail`, `GET /api/audit-trail` (Admin) |
| Thông báo Staff/Citizen + realtime `ReceiveNotification` | `GET /api/notifications`, `PUT /api/notifications/{id}/read`, `PUT /api/notifications/read-all` |
| Push FCM (còi hú) | Dùng `fcmToken` đã đăng ký qua `PUT /api/users/fcm-token` |
| Quy tắc quản trị trạm/xe (xóa trạm → xe `OutOfService`, chặn xóa xe đang làm nhiệm vụ, biển số duy nhất, bán kính phủ sóng 5–50 km) | `/api/stations`, `/api/rescue-units` |
| Số liệu RQ3 (T_AI, T_Operator, T_Response, độ đồng thuận AI–Operator) | `GET /api/benchmark/telemetry-summary` |

### 6.6. 🟡 Bảng đầy đủ: backend đã có — Web / Mobile chưa dùng

| Phân hệ | Endpoint | Web | Mobile |
|---|---|:---:|:---:|
| Auth | `POST /api/auth/refresh` | ✅ | ✅ |
| Incidents | `GET /api/incidents/{id}` | ❌ | ❌ |
| Incidents | `PUT /api/incidents/{id}/lock`, `DELETE …/lock`, `POST …/reveal-phone`, `POST …/block-reporter` | ❌ | — |
| Incidents | `POST /api/incidents` (SOS), `PUT …/cancel` | ✅ | ❌ |
| Users | `GET /api/users/ice-contacts` (+ POST/PUT/DELETE) | ✅ | ❌ |
| Users (quản trị) | `GET/POST /api/users`, `PUT/DELETE /api/users/{id}`, `POST …/lock`, `POST …/unlock`, `PUT …/assign-station-team`, `GET /api/users/station/{stationId}` | ❌ (mock) | — |
| Users | `GET /api/users/my-team` | ❌ | ❌ |
| Dispatch | `GET /recommend`, `GET /available-units`, `POST /assign` | ❌ (mock) | — |
| Dispatch | `GET /my-assignments`, `PUT /assignments/{id}/status`, `POST …/reject`, `POST …/resolve`, `GET /assignments/{id}` | ❌ (mock) | ❌ (mock) |
| Dispatch | `GET /tracking/incident/{id}`, `GET /assignments/incident/{id}` | ❌ | ❌ |
| Rescue units | `GET/POST /api/rescue-units`, `GET/PUT/DELETE /{id}`, `GET /station/{stationId}`, `PUT /{id}/location`, `PUT /{id}/status` | ❌ (mock) | ❌ |
| Stations | `GET/POST /api/stations`, `GET/PUT/DELETE /{id}`, `GET /{id}/staff` | ❌ (mock) | — |
| Traffic | `POST /api/traffic/report`, `GET /api/traffic/active`, `PUT /api/traffic/{id}/resolve` | ❌ (mock `LiveMapPage.tsx:69`) | ❌ |
| Escalation | `GET/POST /api/escalation/rules`, `GET/PUT/DELETE /{id}`, `GET /logs`, `POST /trigger-check` | ❌ | — |
| Settings | `GET/PUT /api/settings/escalation`, `/dispatch`, `GET /defaults` | ❌ (mock) | — |
| Blocked numbers | `GET /api/blocked-numbers`, `POST /{id}/unblock`, `POST /{id}/extend` | ❌ (mock) | — |
| Dashboard | `GET /api/dashboard/stats` | ❌ (mock `overviewAdminService`) | — |
| AI | `POST /api/ai/analyze` | ❌ | ❌ |
| Localization | `GET /api/localization/info` | ❌ | ❌ |
| SignalR | `/hubs/incidents`, `/hubs/tracking` | ❌ | ❌ |

### 6.7. Đính chính các mục trước trong file này

- **Mục 1.1:** "Gửi `Unclassified` vào `verify` bị 400" là **quyết định thiết kế lệch SRS**: SRS (`TriageDecision.FinalSeverityLevel`) cho phép 0, còn backend quy định bác bỏ thì phải dùng `cancel`. Nhóm cần cập nhật SRS cho khớp.
- **Mục 3.1 / 3.3:** Citizen phải `SubscribeIncident` trên **cả** `/hubs/incidents` (nhận `ReceiveIncidentStatus`, `ReceiveAssignmentStatus`) **lẫn** `/hubs/tracking` (nhận `ReceiveRescueUnitLocation`); chỉ nghe tracking hub thì không biết khi nào xe đổi trạng thái. Bỏ câu "Citizen theo dõi xe (không bắt buộc đăng nhập)": giờ bắt buộc token (6.1 #5).
- **Mục 3.2:** bổ sung ràng buộc FR-CIT-02 / FR-CIT-01 cho Mobile: mô tả ≤ 200 ký tự, video ≤ 10 giây, nhấn giữ nút SOS 1.5 giây (`SosPulseButton.tsx`).
- **Mục 3.4:** các dòng Admin "Leo thang / Tài khoản / Xe" trước đây ghi "backend đã có API" là chưa chính xác. Leo thang dùng `/api/settings/escalation` (6.2 h), tài khoản cần thêm `lock`/`unlock` (6.2 j). Xe còn thiếu `crewMemberId`, `maintenanceSince`, `PATCH station`: chưa có trong kế hoạch, cần chốt với backend.
- **Mục 5.3:** thông tin bàn giao liên ngành (đơn vị nhận, người liên hệ, SĐT) **đúng SRS BR-26, giữ lại**; chỉ **chữ ký** và **QR** là ngoài phạm vi.
- **SRS cần cập nhật theo code** (gửi người viết tài liệu):
  - Route trong SRS dạng `/api/v1/...` (`incidents/report`, `map/snapshot`, `location/update`, `assignments/{id}/accept`) ≠ code `/api/...`.
  - Tên sự kiện SignalR (`NewIncident`, `IncidentStatusChanged`, `UnitLocationUpdated`, `EmergencyHub`, `incident_{id}`) ≠ code (`ReceiveNewIncident`, `ReceiveIncidentUpdate`, `ReceiveRescueUnitLocation`, `incident:{id}`).
  - Loại xe: FR-AD-01 và FR-OP-01 liệt kê khác nhau, SRS tự mâu thuẫn.
  - Ngưỡng leo thang: FR-SYS-02 ghi 5 phút, BR-17/MSG46 ghi 3 phút. Đã chốt: **cấu hình qua Settings, mặc định 5 / 2.5 phút**.


---

## 7. Cập nhật đợt 3 (21/10/2026): các mục ở 6.5 backend đã làm xong, kèm contract

> ⚠️ Vẫn **chưa áp migration lên Neon**. Có thêm migration `Missing_Modules`, nên tổng cộng còn 4 migration chờ backend chạy. Migration này **tự chuyển tên tổ đang lưu trong `DependentsNote`** của RescueStaff sang bảng tổ mới.

### 7.1. 🟡 Tổ làm việc (StationTeam) — thay mock `services/stationTeamService.ts`

| Method | Endpoint | Quyền |
|---|---|---|
| GET | `/api/stations/{stationId}/teams` | Admin, Operator, RescueStaff |
| POST | `/api/stations/{stationId}/teams` | Admin, Operator |
| PUT | `/api/stations/{stationId}/teams/{teamId}` | Admin, Operator — gửi **đầy đủ** danh sách thành viên mong muốn |
| DELETE | `/api/stations/{stationId}/teams/{teamId}` | Admin, Operator (thành viên vẫn thuộc trạm) |

Body POST/PUT (khớp `StationTeamInput` của FE, đổi tên trường cho đúng backend):
```json
{
  "name": "Tổ phản ứng nhanh số 1",
  "rescueUnitId": "…hoặc null nếu trực tại trạm",
  "members": [
    { "staffId": "…", "crewRole": "Commander" },
    { "staffId": "…", "crewRole": "Driver" }
  ]
}
```
Response `StationTeamDto`: `{ id, stationId, name, rescueUnitId, rescueUnitPlate, members: [{ staffId, fullName, phoneNumber, crewRole }], isUnderstaffed }`.

| FE (`types/stationTeam.ts`, `shift.ts`) | Backend |
|---|---|
| `vehicleId` | `rescueUnitId` |
| `CrewRole`: `commander`, `driver`, `firefighter`, `rescuer`, `medic` | `Commander`, `Driver`, `Firefighter`, `Rescuer`, `Medic` |
| `StationStaff.teamId` | lấy từ `members` của các tổ, hoặc `teamName` trong `GET /api/users/station/{stationId}` |

Quy tắc kiểm tra giống bản mock của FE:
- Tên tổ không trùng trong trạm (409).
- Tối đa 6 người; tối đa 1 `Commander`.
- Thành viên phải là RescueStaff đang hoạt động của trạm.
- Mỗi người chỉ thuộc 1 tổ (409); mỗi xe chỉ có 1 tổ phụ trách (409).
- Dưới 2 người thì `isUnderstaffed = true` (chỉ cảnh báo).

Thêm/bớt nhân viên khỏi **trạm** vẫn dùng `PUT /api/users/{id}/assign-station-team` `{ stationId }` (bỏ trống `teamName`). Gửi `teamName` vẫn được: backend tự tạo tổ theo tên nếu chưa có, để tương thích ngược.

`GET /api/users/my-team` có thêm `myTeamId`, `myCrewRole`, `myTeamRescueUnitId`, `myTeamRescueUnitPlate`, `myTeamMembers[]` (đồng đội cùng tổ). `teamMembers[]` vẫn là toàn bộ nhân sự của trạm. → Mobile M2 (6.4) dùng các trường này.

`GET /api/stations/{id}/staff` giờ **bắt buộc đăng nhập** (Admin/Operator/RescueStaff); trước đây ai cũng xem được email và SĐT nhân viên.

### 7.2. 🟡 Lịch sử báo cáo của Citizen (FR-CIT-05) — thay cho cách gọi `GET /api/incidents` ở 6.1 #1

```http
GET /api/incidents/my-reports?status=All|Completed|Cancelled&pageIndex=1&pageSize=10
```
Chỉ dành cho **Citizen** đã đăng nhập; mới nhất trước. Mỗi item `MyReportDto` gồm:
- Thông tin sự cố: `id`, `title`, `description`, `locationAddress`, `status`, `severity`, `resolutionSummary`, `cancellationReason`, `mediaUrls[]`.
- Mốc thời gian: **`reportedAt`, `verifiedAt`, `dispatchedAt`, `onSceneAt`, `completedAt`**.
- `dispatchedUnits[]`: `{ plateNumber, unitType, stationName, status }`.

→ Web `CitizenReportsModal.tsx`, Mobile `MyReportsScreen.tsx`.

### 7.3. 🟡 Audit Trail — thay mock `services/admin/auditTrailService.ts`

| Method | Endpoint | Quyền |
|---|---|---|
| GET | `/api/incidents/{id}/audit-trail?pageIndex=&pageSize=` | Operator, Admin |
| GET | `/api/audit-trail?incidentId=&actorId=&action=&from=&to=&pageIndex=&pageSize=` | Admin |

Item: `{ id, incidentId, incidentTitle, actorId, actorName, actorRole, action, description, oldStateJson, newStateJson, timestamp }`. `from > to` → 400 (giống câu báo lỗi FE đang dùng). Danh sách `action`:

`Created`, `AiAnalyzed`, `Verified`, `SeverityOverridden`, `Dispatched`, `AssignmentAccepted`, `AssignmentRejected`, `StatusChanged`, `Escalated`, `DeEscalated`, `Cancelled`, `Completed`, `Closed`, `ReDispatched`, `PhoneRevealed`, `ReporterBlocked`

⚠️ Audit Trail của backend **chỉ ghi các thao tác trên sự cố**. Các thao tác quản trị (sửa trạm/xe/tài khoản/settings) mà mock FE đang ghi vào `auditTrailService.record()` **chưa có** trong backend. Nếu nhóm cần thì báo backend làm thêm `SystemAuditLog` (BR-AD-06).

### 7.4. 🟡 Thông báo (Notifications) — Staff & Citizen

| Method | Endpoint |
|---|---|
| GET | `/api/notifications?unreadOnly=false&pageIndex=1&pageSize=20` |
| GET | `/api/notifications/unread-count` |
| PUT | `/api/notifications/{id}/read` |
| PUT | `/api/notifications/read-all` |

- Item: `{ id, type, title, message, incidentId, dataJson, isRead, readAt, createdAt }`.
- `type`: `NewIncident`, `JobAssigned`, `StatusUpdate`, `Escalation`, `System`.
- **Realtime:** sự kiện **`ReceiveNotification`** trên `/hubs/incidents`, gửi riêng tới đúng người dùng theo token. Không cần `Subscribe`.

Backend tự tạo thông báo khi:

| Sự kiện | Người nhận | `type` | Push ưu tiên cao |
|---|---|---|:---:|
| Operator xác minh sự cố | Người báo | `StatusUpdate` | |
| Giao xe | **Toàn bộ RescueStaff của trạm có xe** | `JobAssigned` | ✅ |
| Giao xe | Người báo ("Đã điều động…") | `StatusUpdate` | |
| Xe `EnRoute` / `OnScene` | Người báo (MSG37 / MSG40) | `StatusUpdate` | |
| Xe từ chối nhiệm vụ | Operator + Admin | `StatusUpdate` | ✅ nếu không còn xe nào |
| Toàn bộ xe nghiệm thu xong | Người báo | `StatusUpdate` | |
| Leo thang | Operator + Admin | `Escalation` | ✅ |

→ Web Staff `StaffMissionAlertModal.tsx`, Mobile `StaffNotificationsModal.tsx`: thay dữ liệu mẫu bằng API + `ReceiveNotification`.

### 7.5. 🟡 Push FCM (còi hú)

- Mobile cần đăng ký token qua `PUT /api/users/fcm-token` sau khi đăng nhập (endpoint đã có).
- Payload `data`: `{ type, incidentId, notificationId }`.
- Lệnh điều phối và leo thang gửi `priority: high`, Android `channelId = "EMERGENCY_DISPATCH"`, `sound = "emergency_alarm"` (iOS: `emergency_alarm.caf`). → **Mobile cần tạo notification channel `EMERGENCY_DISPATCH` và đóng gói file âm thanh `emergency_alarm`**.
- Backend chỉ gửi push thật khi đã cấu hình `Firebase:CredentialPath` (file service-account). Hiện **chưa cấu hình**, nên backend chỉ ghi log; thông báo trong ứng dụng và realtime vẫn hoạt động bình thường.

### 7.6. 🟡 Quy tắc quản trị trạm / xe (FR-AD-01) — Web Admin

| Thay đổi | Việc FE cần làm |
|---|---|
| `POST/PUT /api/stations` nhận thêm **`coverageRadiusKm`** (bắt buộc 5–50, mặc định 10); `StationResponseDto` trả `coverageRadiusKm` | Map với `AdminStation.coverageRadiusKm` (`types/adminFleet.ts`) |
| Xóa trạm (soft delete): **400** nếu còn xe đang làm nhiệm vụ. Thành công thì mọi xe của trạm chuyển `OutOfService`, nhân sự bị gỡ khỏi trạm và tổ (BR-AD-02/03) | Bản mock FE đã có logic tương tự (`StationDeleteResult.affectedVehicleIds`): sau khi xóa, tải lại danh sách xe |
| `PUT /api/rescue-units/{id}` và `PUT /{id}/status`: xe đang làm nhiệm vụ (`Dispatched`/`OnScene`/`Returning` hoặc còn phân công) **không đổi trạm / trạng thái được** (400). Trạng thái `Dispatched`, `OnScene`, `CoolDown` do hệ thống tự đặt; Admin chỉ đặt được `Available` / `Maintenance` / `OutOfService` / `Returning` | Ẩn các lựa chọn đó trong form đổi trạng thái xe |
| `DELETE /api/rescue-units/{id}` đang làm nhiệm vụ → 400 | Hiện `message` |

Các trường FE có nhưng backend **không làm** trong đợt này: `crewMemberId`, `maintenanceSince` (`AdminVehicle`), `headOperatorId` (Operator phụ trách trạm). Nhóm cần chốt có giữ hay bỏ (xem 5.3).

### 7.7. 🟡 Số liệu thực nghiệm RQ2/RQ3 — Web Admin "Tổng quan" / trang nghiên cứu

```http
GET /api/benchmark/telemetry-summary?from=2026-10-01T00:00:00Z&to=2026-10-31T23:59:59Z
```
Quyền: Admin, Operator. Trả về:
- Các chỉ số độ trễ: `tAi`, `aiModelLatency`, `tOperator`, `tOperatorWithAi`, `tOperatorManual`, `tDispatch`, `tResponse`, `tResolution`. Mỗi chỉ số có dạng `{ count, avgMs, medianMs, p95Ms, minMs, maxMs }`.
- `tResponseByAlgorithm`: `{ "NearestAvailable": {...}, "LoadAware": {...}, "Unknown": {...} }`. Để so sánh được RQ2, FE **phải gửi `algorithm` khi `assign`** (6.1 #12).
- `aiAgreement`: `{ sampleCount, accuracy, cohensKappa, overrideRate, labels: ["Unclassified","Level1","Level2","Level3"], confusionMatrix[ai][operator] }`.

### 7.8. Cập nhật bảng 6.6
Các mục ⚪ ở 6.5 nay đã có API thật: StationTeam, `my-reports`, `audit-trail`, `notifications` (cùng `ReceiveNotification`), quy tắc quản trị, `benchmark/telemetry-summary`. Push FCM đã có code, đang chờ cấu hình.


---

## 8. Cập nhật 22/10/2026: Web Operator hiển thị sai khi AI phân loại thất bại

**Ví dụ thật:** sự cố "Hỏa hoạn & Khói khẩn cấp", ảnh là xe ô tô đang cháy. AI local bị quá thời gian chờ nên backend trả kết quả dự phòng:
```json
"severity": "Unclassified",
"aiClassification": {
  "isSuccess": false,
  "severityScore": 0,
  "eventType": "None",
  "confidenceScore": 0,
  "hazardTags": ["Unclassified", "NeedsHumanReview"]
}
```
Màn hình chi tiết sự cố (`IncidentDetailDrawer.tsx`) lại hiện **"Loại sự kiện: Tai nạn"** và **"Cấp độ đề xuất: Cấp 1 · Nhẹ"**, nút Cấp 1 còn được chọn sẵn kèm nhãn **AI**. Operator dễ hiểu nhầm là AI đã đánh giá sự cố này là nhẹ.

### 8.1. 🔴 `Unclassified` bị hiển thị thành Cấp 1, kèm nhãn "AI"
- **Vị trí:** `src/types/incident.ts:186-194` (`SEVERITY_FROM_BACKEND`, `Unclassified: 1`) và dòng 248 (`?? 1`).
- **Sai SRS:**
  - FR-OP-02: Level 0 / Unclassified có **cùng mức ưu tiên với Level 3** và phải được Operator đánh giá thủ công.
  - BR-03: Operator phải tự chọn mức độ.
  - Hiện trạng: chọn sẵn Cấp 1 và gắn nhãn "AI". Chỉ cần bấm "Duyệt" là sự cố cháy bị xác minh thành Level 1, dẫn tới điều thiếu xe.
- **Cần sửa:**
  - Giữ riêng trạng thái "Chưa phân loại" (ví dụ `severity: 0` hoặc `null`). Badge hiện **"Chưa phân loại · Cần đánh giá"** (màu đỏ hoặc xám), không hiện "Cấp 1 · Nhẹ".
  - Ở khối "Xác nhận mức độ nghiêm trọng": **không chọn sẵn nút nào** khi `severity === 'Unclassified'`, và không gắn nhãn `AI` cho nút nào. Operator bắt buộc phải tự chọn Cấp 1, 2 hoặc 3.
  - Chỉ gắn nhãn `AI` khi `aiClassification.isSuccess === true` và `severityScore` nằm trong khoảng 1–3.
  - Hàng đợi (`IncidentRow.tsx`): sự cố Unclassified hiện như mức ưu tiên cao nhất, cùng nhóm với Cấp 3 (backend đã sắp xếp sẵn theo thứ tự này).

### 8.2. 🔴 Loại sự kiện mặc định là "Tai nạn" khi AI không xác định
- **Vị trí:** `src/types/incident.ts:231-238`. Khi `eventType === 'None'` và không có tag `fire`, code luôn rơi vào `'accident'`.
- **Cần sửa:**
  - `eventType === 'None'` hoặc `isSuccess === false`: lấy theo **loại người dân đã chọn khi gửi SOS**. Hiện có thể suy ra từ tiêu đề (`SosModal.tsx:174`: "Hỏa hoạn & Khói…" là cháy, "Tai nạn & Va chạm…" là tai nạn).
  - Nếu không suy ra được thì hiện **"Chưa xác định"**, không tự gán "Tai nạn".

### 8.3. 🟡 Hiện rõ là AI thất bại, đừng chỉ ghi "độ tin cậy thấp"
- Hiện tại: banner "Độ tin cậy thấp. Hình ảnh có thể không khớp với mô tả…" cùng "Độ tin cậy AI 0%".
- Khi `aiClassification.isSuccess === false`, nên thay bằng banner **"AI chưa phân tích được (lỗi hoặc quá thời gian chờ) — vui lòng đánh giá thủ công"**. Ẩn các ô "Độ tin cậy AI" và "Cấp độ đề xuất", hoặc ghi "—".
- `aiClassification.errorMessage` là thông tin kỹ thuật. Không hiện cho Operator, chỉ log ra console nếu cần.

### 8.4. Ghi chú cho FE
- Trường **`BackendSeverityLevel`** (`incident.ts:109`) vẫn còn `Level4` và `Level5`. Backend đã chuẩn hóa chỉ còn `Unclassified`, `Level1`, `Level2`, `Level3` (mục 6). Có thể bỏ hai giá trị cũ khi sửa 8.1.
- AI local chạy trên GPU 4GB của máy dev nên thời gian phân tích dao động từ 30 đến hơn 90 giây. Trong lúc đó sự cố ở trạng thái `AiProcessing`, nên FE hiện "AI đang phân tích…" và chờ sự kiện SignalR cập nhật, không coi đó là lỗi.


---

## 9. Cập nhật 22/10/2026: các chức năng Admin (backend đã xong, FE cần làm)

> Contract đầy đủ: `API_DOCUMENTATION.md` mục 8. Đã áp migration `Admin_Audit_HeadOperator` lên Neon.

### 9.1. ⚪ Quyền xem đội xe: FE hiện tại không phải sửa, chỉ cần biết
- `GET /api/rescue-units` (cùng `/{id}` và `/station/{id}`) giờ **bắt buộc đăng nhập**. Danh sách toàn bộ xe chỉ Admin và Operator xem được. RescueStaff chỉ xem được xe trạm mình, trạm khác trả 403.
- `GET /api/stations` bắt buộc đăng nhập. Ai không quản lý trạm đó sẽ nhận `rescueUnits: []` và `staffMembers: []`.
- Đã rà code Web: chỉ `DispatchContext` / `liveMapService` (nằm dưới `OperatorLayout`) và trang Admin gọi các API này, nên **không bị ảnh hưởng**. Mobile không gọi các API này.
- Nếu sau này màn hình Citizen cần bản đồ trạm, hãy gọi `GET /api/stations` **kèm token**. Citizen chỉ xem xe của sự cố mình qua `tracking/incident/{id}`.

### 9.2. 🔴 Form quy tắc leo thang: bỏ 2 trường đã không còn tác dụng
- **Vị trí:** `components/admin/escalation/EscalationRuleFormDrawer.tsx:33-46, 107-115`.
- **Lý do:** backend đã bỏ `timeoutMinutes` và `expandRadiusPercent` khỏi quy tắc. Ngưỡng thời gian và bán kính giờ chỉnh **chung** ở trang Cài đặt (`PUT /api/settings/escalation`). Trước đây FE sửa 2 trường này nhưng backend không dùng.
- **Cần sửa:**
  - Xóa 2 input đó. Form chỉ còn `minSeverityLevel` (1–3), `notifyRoles` (checkbox Admin / Operator / RescueStaff, gửi dạng chuỗi JSON `["Admin","Operator"]`), `isActive`, `description`.
  - Hiện dòng chỉ đọc lấy từ response: "Đang áp dụng: ngày `effectiveDayThresholdMinutes` phút · đêm `effectiveNightThresholdMinutes` phút (`effectiveNightStart`–`effectiveNightEnd`) · bán kính ×`effectiveRadiusMultiplier`", kèm link sang trang Cài đặt leo thang.
  - `notifyRoles` có giá trị khác 3 role trên thì backend trả 400 kèm `message`.

### 9.3. 🟡 Operator phụ trách trạm: form trạm Admin
- `POST/PUT /api/stations` thêm `headOperatorId` (có thể null). Danh sách để chọn lấy từ `GET /api/users?role=Operator&status=Active`.
- Response có thêm `headOperatorId`, `headOperatorName`, `headOperatorPhone`. Hiện ở bảng trạm và chi tiết trạm.
- Chọn tài khoản không phải Operator, hoặc tài khoản đang bị khóa, thì backend trả 400 kèm `message`.
- Comment ở `types/stationTeam.ts:2` (Operator phụ trách trạm quản lý tổ của trạm mình) mới chỉ là **hiển thị**. Backend chưa giới hạn Operator theo trạm: mọi Operator vẫn quản lý được mọi trạm.

### 9.4. 🔴 Nhật ký quản trị: thay mock bằng API thật
- **Vị trí:** `services/admin/adminSettingsService.ts:87`, `services/admin/blockedNumberService.ts:94, 128` đang gọi `auditTrailService.record(...)` (mock lưu ở client).
- **Cần sửa:** **bỏ toàn bộ `auditTrailService.record`**, vì backend tự ghi khi thao tác thành công. Trang Nhật ký đọc từ:
  ```http
  GET /api/audit-trail/system?entityType=&entityId=&actorId=&action=&from=&to=&pageIndex=1&pageSize=20
  ```
  Item: `{ id, actorName, actorRole, action, entityType, entityId, entityName, description, oldValueJson, newValueJson, ipAddress, timestamp }`.
  `oldValueJson` / `newValueJson` là chuỗi JSON, nên `JSON.parse` rồi hiển thị so sánh trước/sau trong `AuditDetailDrawer.tsx`.
- `entityType`: `Station`, `RescueUnit`, `User`, `StationTeam`, `Settings`, `EscalationRule`, `BlockedNumber`, `Report`.
- `action`: `Created`, `Updated`, `Deleted`, `StatusChanged`, `Locked`, `Unlocked`, `StationAssigned`, `SettingsUpdated`, `Unblocked`, `BlockExtended`, `Exported`.
- Nhật ký thao tác trên sự cố vẫn là `GET /api/audit-trail` (mục 7.3). Trang Admin có thể làm 2 tab: "Sự cố" và "Quản trị".

### 9.5. 🔴 Khóa tài khoản có hiệu lực ngay: Web và Mobile phải xử lý đăng xuất
Backend từ chối token (401) ngay khi tài khoản bị **khóa / xóa / đổi role / đổi trạm**:

1. **Interceptor 401** (`services/apiClient.ts:42`; mobile tương tự):
   - Logic refresh hiện tại đã đúng: đổi role hoặc trạm thì refresh thành công và có token mới; khóa tài khoản thì refresh thất bại và gọi `handleAuthFailure()`.
   - **Cần thêm:** đọc header `X-Auth-Error` (dùng `decodeURIComponent`) để hiện đúng lý do, ví dụ "Tài khoản đã bị khóa.", thay vì thông báo chung.
   - Sửa luôn `getApiErrorMessage`, hiện đang coi mọi 401 là "sai mật khẩu" (đã ghi ở mục 6).
2. **SignalR:** lắng nghe sự kiện **`ForceLogout`** `{ reason }` trên `/hubs/incidents`. Khi nhận được thì hiện `reason`, xóa token, `connection.stop()` và chuyển về trang đăng nhập. Kết nối cũ gọi hub sẽ bị từ chối và bị đóng.
3. Sau khi refresh vì **đổi trạm**: Staff phải tải lại `GET /api/users/my-team` (trạm, tổ, xe mới).

### 9.6. 🟡 Trang Báo cáo / Lịch sử sự cố (Admin): trang mới
| Thao tác | API |
|---|---|
| Bảng lịch sử (phân trang) | `GET /api/reports/incidents` |
| Thẻ số liệu tổng hợp | `GET /api/reports/incidents/summary` |
| Nút "Xuất CSV" / "Xuất PDF" | `GET /api/reports/incidents/export?format=Csv` hoặc `format=Pdf` |

- Bộ lọc dùng chung cho cả 3 API: `from`, `to` (UTC, theo **thời điểm báo cáo**), `stationId`, `status` = `All|Completed|Cancelled`, `severity`, `search`.
- Tải file **phải gửi token**, nên không dùng `<a href>`:
  ```ts
  const res = await apiClient.get('/reports/incidents/export', { params: { ...filters, format: 'Pdf' }, responseType: 'blob' });
  const name = /filename\*?=(?:UTF-8'')?"?([^";]+)/i.exec(res.headers['content-disposition'] ?? '')?.[1] ?? 'bao-cao.pdf';
  const url = URL.createObjectURL(res.data); const a = document.createElement('a'); a.href = url; a.download = decodeURIComponent(name); a.click(); URL.revokeObjectURL(url);
  ```
- Mỗi lần xuất tối đa 5000 dòng. PDF có ghi chú nếu kết quả bị cắt bớt.
- Chỉ Admin dùng được; Operator gọi sẽ nhận 403.


---

## 10. Cập nhật 22/10/2026: mỗi Operator phụ trách 1 trạm, khu vực phục vụ, realtime theo trạm, chỉ đường đường bộ

> Contract đầy đủ: `API_DOCUMENTATION.md` mục 9. Đã áp migration `Station_Scoped_Operations`.
> Dữ liệu hiện tại: Operator `trungtin605@gmail.com` có `stationId` = FPT Station nhưng trạm này chưa có Operator phụ trách trạm. Admin nên vào form trạm FPT để gán.

### 10.1. 🔴 Web Operator: hàng đợi và thao tác theo trạm
- `GET /api/incidents/queue` và `GET /api/incidents` giờ **chỉ trả sự cố của trạm mình**. FE không cần lọc thêm.
- Thao tác trên sự cố của trạm khác trả **403** kèm `message` "Sự cố này thuộc trạm khác phụ trách." → hiện toast bằng `message` này.
- Operator chưa được gán trạm thì nhận 403 "Bạn chưa được Admin phân công trạm phụ trách." → hiện màn hình trống kèm hướng dẫn liên hệ Admin.
- Hiện `responsibleStationName` trên thẻ sự cố và trong chi tiết sự cố.
- **Nút "Chuyển trạm"** trong `IncidentDetailDrawer`:
  - Gọi `POST /api/incidents/{id}/transfer` với body `{ stationId, reason }` (lý do ≥ 5 ký tự).
  - Danh sách trạm lấy từ `GET /api/stations?activeOnly=true`, bỏ trạm hiện tại.
- **Gợi ý xe:**
  - Badge **"Xe hỗ trợ"** khi `isSupportUnit = true` (xe của trạm khác).
  - Hiện `roadDistanceKm` (km đường bộ) thay cho `distanceKm` (chim bay).
  - `isApproximate = true` → thêm chữ "ước lượng".

### 10.2. 🔴 Realtime: thêm listener, giảm polling
Đăng ký trong `services/realtime/incidentHubService.ts`:

| Sự kiện | Việc FE làm |
|---|---|
| `ReceiveOutOfAreaAlert` `{ incidentId, incidentTitle, locationAddress, distanceOutsideAreaKm, serviceAreaName, responsibleStationName }` | Còi + banner đỏ "SOS ngoài khu vực phục vụ" |
| `ReceiveSupportDispatched` (DispatchAssignmentResponseDto) | Toast "Xe {plate} của trạm bạn được điều hỗ trợ sự cố {incidentTitle}" |
| `ReceiveIncidentTransferred` `{ incidentId, fromStationId, toStationId, toStationName, reason, transferredByName }` | Trạm cũ: bỏ sự cố khỏi hàng đợi. Trạm mới: tự nhận thêm `ReceiveNewIncident` |
| `ReceiveRescueUnitStatus` `{ rescueUnitId, plateNumber, stationId, status, previousStatus, coolDownUntil, reason }` | Cập nhật marker / bảng xe tại chỗ. Có thể **giảm `POLL_MS` (`DispatchContext.tsx`, hiện 20s)** xuống 60s, chỉ để dự phòng |
| `ReceiveEscalationAlert` có thêm `tier` (1 / 2) và `responsibleStationId` | `tier = 2` → còi to hơn, nội dung "Cần trạm khác hỗ trợ" |

`ReceiveJobAssigned` giờ **chỉ gửi tới staff trạm có xe**: Web Staff và Mobile không cần tự lọc nữa.

### 10.3. 🟡 Live map: vẽ đúng đường bộ
- `routeTrajectory` giờ là tuyến đường bộ thật từ OSRM (hàng trăm điểm). Backend **đã bỏ đường cong giả**.
- Khi `units[].isApproximateRoute = true` (máy chủ chỉ đường lỗi) thì chỉ có 2 điểm → **vẽ nét đứt** kèm chú thích "Tuyến ước lượng".
  - Web: `hooks/useDispatchRoutes.ts:52-58`, thêm `dashArray`.
  - Mobile: dùng `lineDashPattern` của Polyline.
- `estimatedArrivalMinutes` / `distanceKm` đã theo đường bộ, FE không cần tính lại.
- `REFRESH_MS = 30000` ở `useDispatchRoutes.ts` vẫn hợp lý. Vị trí xe vẫn cập nhật realtime qua `ReceiveRescueUnitLocation` (`/hubs/tracking`).

### 10.4. 🔴 Staff (Web `StaffPage` + Mobile): Operator của mình và live map nhiệm vụ
- `GET /api/users/my-team` → hiện thẻ **"Điều phối viên phụ trách"** từ `stationOperator { fullName, phoneNumber, avatarUrl }`, kèm nút gọi.
- **Live map nhiệm vụ:**
  - Khi có nhiệm vụ đang hoạt động (từ `my-assignments`), mở màn hình bản đồ gọi `GET /api/dispatch/tracking/incident/{incidentId}` (cùng API của Citizen).
  - Vẽ vị trí sự cố, tuyến đường của xe mình (`units[]` theo `rescueUnitId`) và các xe khác cùng sự cố.
  - Gọi `SubscribeIncident(incidentId)` trên `/hubs/tracking` để nhận vị trí xe realtime.
- Staff gọi chi tiết hoặc tracking khi **không** được phân công (hoặc đã xong quá 30 phút) sẽ nhận **403**. Khi đó ẩn nút "Xem bản đồ".
- Sau khi Admin/Operator **chuyển trạm** cho staff, token cũ bị 401 → interceptor tự refresh → **tải lại `my-team`** (mục 9.5).

### 10.5. 🟡 Admin: khu vực phục vụ và Operator phụ trách trạm
- **Trang Cài đặt → "Khu vực phục vụ":**
  - Bản đồ chọn tâm, slider bán kính 1–100 km, ô tên khu vực, công tắc bật/tắt.
  - Lưu bằng `PUT /api/settings/service-area`; đọc bằng `GET /api/settings/service-area`.
  - Vẽ vòng tròn khu vực lên live map của Operator / Admin.
- **Form trạm:** ô chọn Operator phụ trách trạm (mục 9.3).
  - Chỉ liệt kê Operator **chưa phụ trách trạm nào** (`GET /api/users?role=Operator`, lọc `stationId == null` hoặc Operator đang là trưởng chính trạm này).
  - Backend trả 400 nếu chọn Operator đang phụ trách trạm khác.
- **Form tạo/sửa tài khoản** khi người dùng là **Operator:**
  - Ẩn ô chọn trạm, vì backend tự gán trạm của Operator.
  - Ẩn role khác ngoài `RescueStaff`.

### 10.6. 🟡 Citizen (Web + Mobile): cảnh báo ngoài khu vực
- Trước khi gửi SOS, gọi `GET /api/settings/service-area` (công khai, gọi được khi chưa đăng nhập).
- Nếu `enabled` và vị trí GPS cách tâm quá `radiusKm`:
  - Hiện cảnh báo "Vị trí của bạn nằm ngoài khu vực {name}. Yêu cầu vẫn được gửi, nhưng thời gian hỗ trợ có thể lâu hơn. Nếu nguy cấp hãy gọi 114 / 115."
  - **Không chặn** nút gửi.
- Response SOS có `isOutOfServiceArea`, `distanceOutsideAreaKm` → hiển thị lại trong màn hình theo dõi.


---

## 11. Trả lời "Backend Tasks — Gap Analysis" (23/10/2026)

> Contract chi tiết: `API_DOCUMENTATION.md` mục 10. Đã áp migration `Incident_Cancellation_EventType`.

### 11.1. Bảng trả lời 21 task

| ID | Kết quả | FE cần làm |
|---|---|---|
| DB-01 | ✅ **Đã sửa**: Admin đổi trạm xe thì tọa độ = trạm mới. Migration đã đưa xe rảnh về đúng trạm | Không |
| DB-02 | ⚠️ Backend xử lý | **Không chạy SQL trong tài liệu FE** (xem 11.3) |
| API-01 | ✅ **Đã sửa** | Gửi `reasonCode` khi Operator hủy; hiển thị `cancellationReason`, `cancelledByName`, `cancellationNote` |
| API-02 | ✅ **Đã sửa**: `?statuses=Verified,Dispatched,InProgress,Escalated&pageSize=200` | **Thay 4 request song song trong `incidentService.getDispatchBoard()` bằng 1 request** |
| API-03 | ✅ **Đã sửa**: trường `confirmedEventType` | Xem 11.2 |
| API-04 | Đã có từ trước | Gửi `allowExtraUnits: true` + `notes ≥ 5` cho Cấp 1–2. Cấp 3 tối đa 5 xe |
| API-05 | ✅ **Đã thêm** `GET /api/dispatch/assignments/active` | Thay vòng gọi `assignments/incident/{id}` |
| API-06 | Đã có | Trạng thái xe sau nghiệm thu tên là **`CoolDown`** (không có `Recovering`). `evidenceMediaUrls` ≥ 1, `victimsAssistedCount` bắt buộc |
| API-07 | Đã có | Không |
| API-08 | ✅ **Đã thêm** `stationId`, `status` | Tùy chọn |
| API-09 | Đã có: `stationId = null` thì tự rời tổ | Không |
| RT-01 | Đã có (22/10) | Tên đúng là **`ReceiveRescueUnitStatus`** (không phải `ReceiveRescueUnitStatusUpdate`). Xem mục 10.2 |
| RT-02 | ✅ **Đã thêm** `ReceiveIncidentLock` | Cập nhật badge khóa ngay; vẫn gia hạn lock mỗi 60s (khóa 2 phút) |
| RT-03 | Payload là `TrafficHotspotResponseDto` (`liveMapService.ts`) | Gõ kiểu cho listener |
| BIZ-01 | ✅ **Đã bổ sung**: audit `DeEscalated` + đóng log leo thang | Không |
| BIZ-02 | ✅ **Đã thêm** worker 24h (chỉ sự cố **chưa xác minh**) | Hiển thị `AutoExpired` = "Tự hủy do quá hạn" |
| BIZ-03 | ✅ **Đã sửa**: ca `Unclassified` bắt buộc `operatorNotes ≥ 5` | Bắt buộc ô lý do khi duyệt ca chưa phân loại |
| BIZ-04 | Đã có. Không có trạng thái `OnMission`: xe đang làm nhiệm vụ là `Dispatched` / `OnScene` / `Returning` | Ẩn tùy chọn bảo trì khi xe ở 3 trạng thái này |
| BIZ-05 | Đã có (audit `PhoneRevealed`) | Không |
| RQ-01 | ✅ **Đã thêm** `GET /api/benchmark/incidents?format=Csv` | Nút "Tải dữ liệu thực nghiệm" ở trang nghiên cứu |
| RQ-02 | Đã có (`DispatchAssignment.dispatchAlgorithm`) | Luôn gửi `algorithm` khi `assign` |

### 11.2. 🔴 Sửa body `verify` (tài liệu FE ghi sai tên trường)
| FE đang ghi | Đúng |
|---|---|
| `overrideSeverity` | `confirmedSeverity` (`Level1` / `Level2` / `Level3`) |
| `reason` | `operatorNotes` |
| `overrideEventType: "Fire"` | `confirmedEventType: "FireExplosion"` hoặc `"TrafficAccident"` |
| `confirmedTags` | Không có trường này |

- Khi `incident.eventType === "None"`: **bắt buộc chọn** Cháy nổ / Tai nạn.
- Khi `severity === "Unclassified"` hoặc đổi mức độ so với AI: **bắt buộc** `operatorNotes ≥ 5` ký tự.

### 11.3. ⚠️ Không chạy các câu SQL trong tài liệu FE
- **DB-01:** dùng cột `HasLiveGps` và API `PUT /rescue-units/{id}/station`, cả hai **không tồn tại**. Backend đã sửa bằng migration.
- **DB-02:** `Status` lưu dạng **số**, nên `'Dispatched'` không khớp. `InProgress` không phải trạng thái phân công. Nếu chỉ đổi phân công thành `Cancelled` thì xe vẫn kẹt `Dispatched` và sự cố không đóng. Cách đúng: hủy **sự cố** qua `PUT /api/incidents/{id}/cancel` (Admin). Backend sẽ tự thu hồi xe, ghi audit và phát realtime.

### 11.4. Dữ liệu hiện tại (23/10)
- Chỉ còn 1 trạm (FPT Station). Tài khoản `operator@emergencydispatch.com` vẫn trỏ tới trạm Q1 đã xóa nên không thấy sự cố nào. Admin cần gán lại.
- Lượt đang chạy: xe **51A-115.01** → "Emergency SOS Alarm" (`Accepted`, từ 22/10 20:27).


---

## 12. Cập nhật 23/10/2026: thông báo song ngữ vi / en cho các API mới

Các thông báo lỗi và thành công của các module mới (trạm phụ trách, xe, tổ, điều phối, leo thang, khu vực phục vụ, báo cáo, khóa phiên, chuyển trạm, verify…) đã **song ngữ**. FE chọn ngôn ngữ như sau:

| Kênh | Cách chọn ngôn ngữ |
|---|---|
| REST API | Header `Accept-Language: en` (hoặc `vi`), hoặc query `?culture=en` |
| SignalR (`/hubs/incidents`, `/hubs/tracking`) | Thêm `?culture=en` vào URL khi kết nối. Ví dụ: `withUrl(`${HUB}/incidents?culture=${lang}`, { accessTokenFactory })`. `HubException` (VD "You do not have permission to track this incident.") trả theo ngôn ngữ này |
| Header `X-Auth-Error` (401 do khóa / đổi quyền / đổi trạm) | Theo `Accept-Language` của request. Nhớ dùng `decodeURIComponent` |
| Lỗi validation (400 `errors{}`) | Theo `Accept-Language` |

Hai loại thông báo **giữ nguyên tiếng Việt**:
- **Nội dung thông báo và push** (`/api/notifications`, FCM): lưu vào DB lúc tạo và gửi cho **người khác**, nên không biết trước ngôn ngữ người nhận.
- **Mô tả audit trail / nhật ký quản trị:** dữ liệu lưu vết nội bộ.

Khi đổi ngôn ngữ trong app, FE cần **kết nối lại SignalR** với `culture` mới.


---

## 13. Cập nhật 23/10/2026: bổ sung sự kiện realtime

> Contract: `API_DOCUMENTATION.md` mục 11.

| Sự kiện | Màn hình nên dùng | FE / Mobile cần làm |
|---|---|---|
| `ReceiveRescueUnitLocation` (`/hubs/tracking`) | Live map Operator, live map Staff, tracking Citizen | Payload **giữ nguyên tên trường cũ**, chỉ thêm `plateNumber`, `stationId`. Gửi GPS bằng **REST hay hub đều được phát realtime**. Không cần gửi `incidentId` nữa: server tự gắn |
| `ReceiveRescueUnitStatus` | Live map, danh sách xe Admin / Operator | Có thêm `unitType`, `latitude`, `longitude`. `isDeleted = true` → xóa marker và dòng xe; xe chưa có trong danh sách → thêm mới |
| `ReceiveIncidentUpdate` khi leo thang | Hàng đợi / dispatch board | Sự cố leo thang đổi badge `Escalated` ngay, không cần chờ poll |
| `ReceiveTeamChanged` | Web: trang Tổ của Operator. Staff Web / Mobile: "Tổ của tôi" | Nhận được thì gọi lại `GET /api/stations/{id}/teams` hoặc `GET /api/users/my-team` |
| `ReceiveSettingsChanged` | Live map (vòng khu vực phục vụ), trang Cài đặt | `key = serviceArea` → gọi lại `GET /api/settings/service-area` và vẽ lại vòng tròn. `escalation` / `dispatch` → tải lại nếu đang mở trang Cài đặt |
| `ReceiveNotificationRead` | Chuông thông báo (mọi thiết bị) | Cập nhật badge bằng `unreadCount`; `all = true` → đánh dấu đã đọc toàn bộ danh sách đang hiển thị |

Với các sự kiện trên, có thể **giảm hoặc bỏ polling** (`DispatchContext.tsx` `POLL_MS = 20000`, `useDispatchRoutes.ts` `REFRESH_MS = 30000`). Nên giữ một lần poll dự phòng khoảng 60–120s, phòng khi mất kết nối SignalR.


---

## 14. Cập nhật 26/10/2026: mobile chưa nối các luồng nghiệp vụ (rà soát Report7)

> Chi tiết đối chiếu tài liệu với code: `D:\SEP490\REVIEW_documentTotal.md`, mục D.

Report7 mô tả mobile gửi SOS, lấy GPS, có bản đồ, realtime và push, nhưng `emergency-dispatch-mobile` hiện mới gọi API `auth`, `user`, `media`. Backend đã có đủ API cho các luồng dưới đây.

| Việc mobile cần làm | API / sự kiện backend có sẵn |
|---|---|
| Gửi SOS: upload ảnh rồi gửi sự cố (ảnh không bắt buộc) | `POST /api/media/upload` → `POST /api/incidents` (cho phép khách chưa đăng nhập; bị chặn 3 phút nếu vừa gửi) |
| Lấy GPS thật (thêm `expo-location`), bỏ tọa độ cứng `10.7712` | Gửi kèm `latitude`, `longitude` trong `POST /api/incidents` |
| Citizen theo dõi xe đang tới | `/hubs/tracking` → `ReceiveRescueUnitLocation`; `/hubs/incidents` → `ReceiveIncidentUpdate` |
| Staff nhận lệnh, cập nhật trạng thái `Accepted → EnRoute → OnScene → Completed`, gửi báo cáo hoàn tất (≥ 1 ảnh) | Các endpoint `/api/dispatch/...` (API_DOCUMENTATION.md) + `ReceiveAssignmentStatus` |
| Staff gửi GPS định kỳ 5–10 s khi đang `EnRoute` | REST cập nhật vị trí xe hoặc hub `/hubs/tracking` |
| Đăng ký token FCM | `PUT /api/users/fcm-token` (backend cần cấu hình `Firebase:CredentialPath` thì mới gửi push thật) |
| Bản đồ (Safety Map / Tactical Map) | Chưa có thư viện bản đồ. Chọn một (react-native-maps hoặc WebView + Leaflet) rồi sửa lại tài liệu (hiện đang ghi Mapbox) |

Nếu nhóm quyết định để luồng citizen chạy trên **web/PWA** thay vì mobile, cần ghi rõ điều đó trong Report7 (mục phạm vi) để không bị hỏi.


---

## 15. Cập nhật 27/10/2026: siết bảo mật và validation (backend, không đổi API)

| Thay đổi | Ảnh hưởng tới FE / Mobile | Cần làm |
|---|---|---|
| **Access token còn 60 phút** (trước đây 24 giờ) | Token hết hạn thường xuyên hơn. Web (`apiClient.ts`) và mobile (`api/client.ts`) đã tự gọi `/auth/refresh` khi gặp 401 nên vẫn chạy | **SignalR**: dùng `accessTokenFactory` đọc token mới nhất từ storage (không truyền chuỗi token cố định), để khi kết nối lại sau 60 phút vẫn dùng token đã refresh. `expiresAt` trong response đăng nhập là hạn **refresh token** (7 ngày), đừng dùng nó để đoán hạn access token |
| **CORS theo danh sách origin** | Local: `localhost` / `127.0.0.1` mọi cổng và IP LAN vẫn gọi được. Origin lạ bị chặn | Khi deploy web, báo backend domain để thêm vào `Cors:AllowedOrigins` |
| **CCCD phải đúng 12 chữ số** (`PUT /api/users/me`, `citizenIdNumber`) | Gửi sai → 400, `errors.CitizenIdNumber` = "Số CCCD phải gồm đúng 12 chữ số." (theo `Accept-Language`). Chuỗi rỗng vẫn hợp lệ | Thêm kiểm tra 12 số ở form hồ sơ (web + mobile) để báo lỗi trước khi gửi |
| **SĐT người báo SOS** (`reporterPhone`): sửa regex, ký tự `\|` không còn lọt qua | Không đổi với số hợp lệ `0` / `+84` + đầu số 3, 5, 7, 8, 9 + 8 số | Không cần làm gì |


---

## 16. Cập nhật 27/10/2026: chống ghi đè khi nhiều người cùng sửa (409 CONFLICT)

Backend nay kiểm tra phiên bản dữ liệu (`xmin`) trên **sự cố** và **lượt điều phối**. Không đổi body hay response khi thành công.

| Tình huống | Trước đây | Bây giờ | FE / Mobile cần làm |
|---|---|---|---|
| Hai Operator cùng thao tác một sự cố (xác minh / hủy / điều xe / chuyển trạm) gần như cùng lúc | Người lưu sau ghi đè người lưu trước, có thể ra trạng thái sai (VD sự cố đã hủy lại thành `Dispatched`) | Người lưu sau nhận **409**, `errorCode: "CONFLICT"` | Khi nhận 409 + `CONFLICT`: hiện `message`, **tải lại chi tiết sự cố** (`GET /api/incidents/{id}`) rồi cho người dùng thao tác lại. Không tự động gửi lại request |
| Staff bấm "Hoàn tất" (`POST /api/dispatch/assignments/{id}/resolve`) hai lần, hoặc từ hai thiết bị | Lần sau trả **500** | Lần sau trả **400** "Nhiệm vụ đã ở trạng thái 'Completed', không thể nghiệm thu." | Mobile / Staff web: khóa nút trong lúc gửi; nhận lỗi này thì tải lại `GET /api/dispatch/my-assignments` (nhiệm vụ đã xong) |
| Hai xe của cùng một sự cố nghiệm thu gần như cùng lúc | Có thể không bên nào đóng sự cố → sự cố kẹt `InProgress` dù mọi xe đã xong | Các lần nghiệm thu cùng sự cố chạy tuần tự, xe cuối cùng luôn đóng sự cố | Không cần làm gì |
| Đổi trạng thái nhiệm vụ (`PUT /api/dispatch/assignments/{id}/status`) đồng thời từ hai thiết bị | Người lưu sau ghi đè | Người lưu sau nhận **409** `CONFLICT` | Tải lại `GET /api/dispatch/my-assignments` |
| Operator xác minh sự cố khi AI **đang chạy** (17–33 s) | AI xong sẽ **ghi đè** mức độ Operator đã chọn và đưa trạng thái về `AiProcessed` | Kết quả AI chỉ được lưu để tham khảo, **không** đổi mức độ / trạng thái Operator đã xác minh | Không cần làm gì. Nếu từng thấy "mức độ tự nhảy lại sau khi xác minh" thì lỗi đó đã được sửa |

Lỗi 409 do **khóa mềm** (Operator khác đang giữ sự cố) vẫn như cũ, cũng dùng `errorCode: "CONFLICT"`, nên có thể xử lý chung: hiện `message`, tải lại dữ liệu.


---

## 17. Cập nhật 28/10/2026: vá lỗ hổng bảo mật (rate limit, OTP, phân quyền)

| Thay đổi | Ảnh hưởng | FE / Mobile cần làm |
|---|---|---|
| **Rate limit mới** (chi tiết: `API_DOCUMENTATION.md` mục 1): đăng ký / quên mật khẩu / gửi lại OTP **5 lần / 10 phút / IP**; nhập OTP 10 / phút; upload 30 / phút; báo kẹt xe 5 / phút | Vượt giới hạn → **429**, **body rỗng** (không có `message`) | Bắt 429 ở mọi màn hình trên và hiện thông báo tự viết, VD "Bạn thao tác quá nhanh, vui lòng thử lại sau ít phút". Nút "Gửi lại mã" nên đếm ngược ~60 s |
| **OTP sai 5 lần → mã bị hủy** (`verify-email`, `reset-password`) | Lần sai thứ 5 trả 400 "Mã xác thực đã bị vô hiệu do nhập sai quá nhiều lần. Vui lòng yêu cầu mã mới." | Màn hình nhập OTP: khi gặp message này, xóa ô nhập và đưa người dùng về bước "Gửi lại mã" / "Quên mật khẩu" |
| **`mediaUrls` (SOS) chỉ nhận URL do `POST /api/media/upload` trả về** | URL ngoài (link ảnh trên mạng, đường dẫn local) → 400 | Luôn upload trước rồi dùng đúng `data.url` trả về (web `SosModal.tsx` đang làm đúng). Mobile khi nối SOS cũng làm vậy |
| **`POST /api/ai/analyze` chỉ cho Operator / Admin** | Citizen / khách gọi → 401 / 403 | Mobile: xóa `Endpoints.AI.ANALYZE` (hiện không dùng). Citizen không cần gọi AI trực tiếp: gửi SOS là AI tự chạy |
| **`GET /api/dispatch/assignments/{id}` kiểm tra quyền** | Citizen chỉ xem được lượt điều phối của sự cố mình báo; Staff chỉ xem lượt của trạm mình → khác thì **403** | Citizen theo dõi xe nên dùng `GET /api/dispatch/tracking/incident/{incidentId}` |
| Tài khoản demo `admin@gmail.com` / `123123` | Không còn bị **reset** mỗi lần khởi động; không được tạo khi chạy Production | Đừng dùng tài khoản này cho demo / bảo vệ. Dùng `admin@emergencydispatch.com` |


---

## 18. Cập nhật 30/10/2026: Operator tự tạo sự cố và điều xe

Backend có API mới **`POST /api/incidents/operator`** (Operator, Admin). Chi tiết body và response: `API_DOCUMENTATION.md` mục 10.10.

Dùng khi Operator biết có sự cố từ bên ngoài (điện thoại, bộ đàm, camera, nhân viên nhìn thấy) mà **chưa có ai gửi SOS qua app**. Sự cố được xác minh ngay theo loại và mức Operator chọn, không qua AI, thuộc trạm của Operator. Có thể điều xe luôn trong cùng request.

| Việc FE (web console Operator) | Ghi chú |
|---|---|
| Thêm nút **"Tạo sự cố"** trên Live Map / hàng đợi | Mở form tạo sự cố |
| Form gồm: vị trí (chọn trên bản đồ, điền `latitude`/`longitude` + `locationAddress`), **kênh biết tin** `source` (`PhoneCall` / `Radio` / `Cctv` / `FieldObservation` / `Other`), **loại** `eventType` (`FireExplosion` / `TrafficAccident`), **mức độ** `severity` (`Level1`–`Level3`), **nội dung tin báo** `operatorNotes` (≥ 5 ký tự, bắt buộc), người báo tin và SĐT (tùy chọn), ảnh (tùy chọn, upload trước qua `POST /api/media/upload`) | Thiếu hoặc sai trường → 400 kèm `errors[]` |
| Bước **chọn xe** (tùy chọn) | Gợi ý xe: tạo sự cố trước rồi gọi `GET /api/dispatch/recommend?incidentId=…` như ca thường. Hoặc chọn sẵn xe và gửi `rescueUnitIds` cùng lúc tạo |
| Xử lý response | `data.incident` là sự cố mới. `dispatchSucceeded = true` → hiện "Đã điều N xe". `false` → hiện `dispatchMessage` và mở lại bước chọn xe (sự cố **đã được tạo**, không tạo lại). `null` → không yêu cầu điều xe |
| Hiển thị nguồn | `IncidentResponseDto` có trường mới **`source`**. Khác `CitizenApp` → gắn nhãn, VD "Operator tạo · Điện thoại", để phân biệt với SOS từ người dân |
| Realtime | Không cần làm gì thêm: các Operator khác nhận `ReceiveNewIncident` như SOS thường, Staff nhận `ReceiveJobAssigned` nếu có điều xe |

---

## 19. Cập nhật 03/11/2026: Operator xem nhân viên chưa có trạm ("Add existing staff")

**Lỗi:** nút "Add existing staff" ở `StationTeamsPage.tsx` không bao giờ hiện. `stationTeamService.loadStaff()` gọi `GET /api/users?role=RescueStaff`, nhưng với Operator API này chỉ trả nhân viên **thuộc trạm của Operator**, nên `candidates` (nhân viên `!stationId`) luôn rỗng.

**Backend đã thêm API mới** **`GET /api/users/unassigned-staff?pageIndex=1&pageSize=20&search=`** (Admin, Operator). Trả nhân viên cứu hộ đang hoạt động chưa thuộc trạm nào, của toàn hệ thống. Response giống `GET /api/users` (`PaginatedResultDto<UserResponseDto>`) nhưng chỉ có thông tin liên hệ (`id`, `fullName`, `email`, `phoneNumber`, `avatarUrl`, `role`, `status`, `stationId = null`), không có CCCD / y tế. `pageSize` tối đa 100.

| Việc FE (web, `src/services/stationTeamService.ts`) | Ghi chú |
|---|---|
| Thêm hàm tải ứng viên gọi `GET /users/unassigned-staff` (lặp trang tới khi `hasNextPage = false`, `pageSize` 100) | Giữ `loadStaff()` cũ cho danh sách nhân viên trong trạm |
| Gộp kết quả vào `rescueStaff` (hoặc state riêng `unassignedStaff`) để `candidates` trong `StationTeamsPage.tsx` (dòng ~75) có dữ liệu | Không đổi điều kiện `!s.stationId && !s.isLocked`: API chỉ trả tài khoản `Active` |
| Thêm nhân viên vào trạm: giữ nguyên `addStaff()` → `PUT /users/{id}/assign-station-team` với `stationId` = trạm của Operator | Backend đã cho Operator kéo nhân viên **chưa có trạm** về trạm mình; nhân viên trạm khác → 403 |
| Sau khi thêm, tải lại cả 2 danh sách | Nhân viên vừa thêm bị đăng xuất để nhận token mới có `StationId` (đã có sẵn) |
| Ô tìm kiếm trong hộp thoại (tùy chọn) | Truyền `search` (tên / email / SĐT) |

---

## 20. Cập nhật 03/11/2026: giao đội giải tỏa điểm nghẽn giao thông (Traffic Hotspot)

Điểm nghẽn (hotspot) vẫn là **luồng phụ, không chia cấp độ**, nhưng giờ Operator có thể **giao một xe / đội xuống phân luồng, giải tỏa**. Chi tiết API: `API_DOCUMENTATION.md` mục 6.1–6.7.

Vòng đời: `Active → Assigned → Resolved`, `Active → Expired` (hết TTL), `Assigned → Active` (rút đội). Hotspot `Assigned` không tự hết hạn.

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Hiển thị `status` + `assignedUnitPlate` trên marker / popup hotspot | Web Live Map (Operator) | Gợi ý màu: Active (cam), Assigned (xanh dương + biển số xe). Dùng `isActive` / `status` thay vì tự tính từ `expiresAt` |
| Nút **"Giao đội xử lý"** trên popup hotspot `Active` của trạm mình → chọn xe `Available` của trạm (ưu tiên `PolicePatrol`) → `PUT /api/traffic/{id}/assign` `{ rescueUnitId, notes }` | Web Live Map | 409 → hiện `message` (xe vừa bận / hotspot đã có xe) và tải lại |
| Nút **"Rút đội"** (hotspot `Assigned`) → hỏi lý do ≥ 5 ký tự → `PUT /api/traffic/{id}/unassign` `{ reason }` | Web Live Map | Dùng khi cần xe cho sự cố khẩn cấp |
| Nút **"Đã giải tỏa"** → `PUT /api/traffic/{id}/resolve` kèm ô ghi chú tùy chọn `{ note }` | Web (Operator) + cổng `/staff` + mobile staff | Hotspot `Assigned`: chỉ staff trạm của xe được giao (khác trạm → 403) |
| Lắng nghe **`ReceiveTrafficTaskAssigned`** (`action`: `Assigned` / `Unassigned` / `Resolved`) | Staff (web `/staff`, mobile) + Operator | Staff: `Assigned` → hiện thẻ nhiệm vụ "Giải tỏa ùn tắc" (tiêu đề, địa chỉ, mức kẹt, `notes`), có nút "Đã giải tỏa". `Unassigned` / `Resolved` → ẩn thẻ |
| Push notification loại mới **`TrafficTask`** (`data.hotspotId`, `data.action`) | Mobile staff | Chạm vào → mở thẻ nhiệm vụ giải tỏa |
| Trang Audit (admin): thêm nhãn cho 3 action mới `TrafficTaskAssigned`, `TrafficTaskUnassigned`, `TrafficResolved`, entity `TrafficHotspot` | `auditMeta.ts` + i18n vi/en `admin/monitoring.ts` | Hiện đang không có icon / nhãn cho các giá trị này |
| Nút "Báo kẹt xe" ở cổng staff đang ghi "Chưa có API" | `StaffQuickActionPanel.tsx` | API đã có từ trước: `POST /api/traffic/report` |
| Citizen báo kẹt xe (UC-24) | Web citizen + mobile | Chưa client nào gọi `POST /api/traffic/report` |

## 21. Cập nhật 04/11/2026: đổi mức độ, yêu cầu hiện trường, gom báo cáo trùng, người báo bổ sung thông tin

Chi tiết API: `API_DOCUMENTATION.md` mục 12. Backend đã xong và đã test (unit + E2E trên Postgres local). Phần dưới là việc của FE / mobile.

### 21.1. Đổi mức độ sau xác minh (Operator web)

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Nút **"Đổi mức độ"** trên chi tiết sự cố đã xác minh (`Verified` / `Dispatched` / `InProgress` / `Escalated`) → chọn Level 1–3, tùy chọn đổi loại, ô lý do ≥ 5 ký tự → `PUT /api/incidents/{id}/severity` | Incident detail (Operator) | Hiện `message` trả về (có thể nhắc rút bớt xe khi hạ mức) |
| Staff nhận push "NÂNG MỨC ĐỘ SỰ CỐ → LevelX" / "Điều chỉnh mức độ" (`StatusUpdate`) | Mobile staff, web `/staff` | Làm mới thẻ nhiệm vụ khi nhận `ReceiveIncidentUpdate` |

### 21.2. Yêu cầu từ hiện trường (Backup / Other)

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Nút **"Yêu cầu chi viện"** và **"Báo vấn đề khác"** trên thẻ nhiệm vụ đang chạy (`Accepted` / `EnRoute` / `OnScene`) → `POST /api/dispatch/assignments/{assignmentId}/requests` | Mobile staff, web `/staff` | Backup: số xe 1–5, loại xe (tùy chọn), mô tả (tùy chọn). Other: mô tả bắt buộc ≥ 5 ký tự. 409 → đã có yêu cầu cùng loại đang chờ |
| Hiện trạng thái yêu cầu của đội (`GET /api/incidents/{id}/field-requests`) + nút **"Hủy yêu cầu"** (`PUT /api/field-requests/{id}/cancel`) | Mobile staff, web `/staff` | Cập nhật theo `ReceiveFieldRequest` |
| Panel **"Yêu cầu từ hiện trường"** (`GET /api/field-requests`, cũ nhất trước, hiện `ageMinutes`, tô đỏ khi có `escalatedAt`) | Web Operator (dashboard / Live Map) | Lắng nghe `ReceiveFieldRequest` để thêm / cập nhật / bỏ dòng |
| Nút trên mỗi yêu cầu: **Tiếp nhận** (`acknowledge`), **Giao thêm xe** (mở màn chọn xe, gọi `POST /api/dispatch/assign` kèm `fieldRequestId` — yêu cầu tự Fulfilled), **Đã đáp ứng** (`fulfill`, ghi chú tùy chọn), **Từ chối** (`decline`, lý do ≥ 5) | Web Operator | Gợi ý loại xe = `requestedUnitType`, số xe = `quantity` |
| Push mới cho Operator ("YÊU CẦU CHI VIỆN TỪ HIỆN TRƯỜNG", `data.fieldRequestId`) và cho staff khi được phản hồi | Web + mobile | Chạm vào → mở yêu cầu |
| Admin: ô cấu hình **"Ngưỡng chờ yêu cầu hiện trường (phút)"** = `fieldRequestThresholdMinutes` trong form `PUT /api/settings/escalation` (> 0, bước 0.5, mặc định 3) | Web Admin — Settings | Quá ngưỡng → Admin nhận push `Escalation` "YÊU CẦU HIỆN TRƯỜNG QUÁ HẠN" |

### 21.3. Gom báo cáo trùng (BR-07)

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Form SOS: thêm lựa chọn **"Loại sự cố: Cháy nổ / Tai nạn / Không rõ"** → gửi `reportedEventType` (`FireExplosion` / `TrafficAccident` / bỏ trống) | Mobile citizen + web citizen | Giúp gom đúng và tách đúng |
| Sau khi gửi SOS, nếu response có `linkedTo`: hiện màn **"Sự cố này đã được báo"** (tiêu đề, địa chỉ, khoảng cách, biển số các xe đang tới) + nút **"Đây là sự cố khác"** → `PUT /api/incidents/{id}/unlink` (khách gửi kèm `guestCancellationToken`) | Mobile citizen + web citizen | Vẫn cho người dân bổ sung thông tin (21.4) và theo dõi sự cố gốc qua `linkedTo.incidentId` |
| Hiển thị trạng thái mới **`Linked`** (9) ở lịch sử báo cáo / chi tiết | Citizen, Operator, Admin | Gợi ý nhãn vi "Đã gộp vào sự cố đang xử lý" / en "Linked to an ongoing incident". Báo cáo `Cancelled` + `cancellationReason = Duplicate` hiện link tới `linkedToIncidentId` |
| Chi tiết sự cố gốc: badge **"+N người cùng báo"** (`linkedReportCount`) và tab **"Báo cáo đã gom"** (`GET /api/incidents/{id}/linked-reports`) với nút **Tách** (`unlink`) / **Xác nhận trùng** (`confirm-duplicate`) | Web Operator | Dòng có `isOutlier = true` tô vàng "Cần kiểm tra"; hiện `quickCheckEventType` (YOLO) và ảnh |
| Báo cáo được tách hoặc được trả về khi gốc bị hủy sẽ phát `ReceiveNewIncident` như SOS mới | Web Operator | Không cần xử lý riêng |
| Admin: form **"Gom báo cáo trùng"** (`GET/PUT /api/settings/duplicate-detection`: bật / tắt, bán kính 20–2000 m, khung thời gian 1–120 phút) | Web Admin — Settings | Mặc định bật, 200 m, 15 phút |

Lưu ý triển khai: kiểm tra nhanh ảnh của báo cáo gom dùng YOLO (`YoloService:Enabled = true`). YOLO tắt thì báo cáo có ảnh vẫn được gom theo vị trí / thời gian / loại, chỉ không có lớp tự tách bằng ảnh.

### 21.4. Người báo bổ sung thông tin

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Nút **"Bổ sung thông tin"** trên màn theo dõi SOS (kể cả khi `Linked`) → ô ghi chú + chọn tối đa 5 ảnh (upload qua `POST /api/media/upload` trước) → `POST /api/incidents/{id}/supplements` | Mobile citizen + web citizen | Khách gửi kèm `guestCancellationToken`. Ẩn nút khi sự cố `Completed` / `Cancelled`. 429 → đã đủ 20 lần |
| Mục **"Thông tin bổ sung từ người báo"** (`GET /api/incidents/{id}/supplements`) + lắng nghe `ReceiveIncidentSupplement` | Web Operator (chi tiết sự cố), mobile staff + web `/staff` (thẻ nhiệm vụ) | Staff đang xử lý nhận push ưu tiên cao "Người báo bổ sung thông tin hiện trường" |

### 21.5. Audit + i18n

* Trang audit trail sự cố: thêm nhãn / icon cho `AuditAction` 19–30 (`SeverityChanged`, `FieldRequestCreated`, `FieldRequestAcknowledged`, `FieldRequestFulfilled`, `FieldRequestDeclined`, `FieldRequestCancelled`, `FieldRequestEscalated`, `ReportLinked`, `ReportUnlinked`, `DuplicateConfirmed`, `SupplementAdded`, `LinkedReportsRestored`).
* Enum mới cho TypeScript: `FieldRequestType { Backup, Other }`, `FieldRequestStatus { Open, Acknowledged, Fulfilled, Declined, Cancelled }`, `IncidentStatus.Linked`.
* Sự kiện SignalR mới trên `/hubs/incidents`: `ReceiveFieldRequest`, `ReceiveIncidentSupplement`.

## 22. Cập nhật 04/11/2026: chặn SOS ngoài khu vực phục vụ ở server

Backend: cấu hình khu vực phục vụ có thêm `rejectOutside` (mặc định `true`). Khi khu vực đang bật (`enabled = true`) và `rejectOutside = true`, `POST /api/incidents` (và `/api/incidents/sos`) của người dân / khách ở ngoài bán kính bị từ chối, **không tạo sự cố**:

* HTTP **422**, `errorCode = "OUT_OF_SERVICE_AREA"`, `message` song ngữ, ví dụ: *"Vị trí của bạn nằm ngoài khu vực phục vụ "Khu Công nghệ cao" khoảng 2.3 km nên không thể gửi SOS qua ứng dụng. Nếu khẩn cấp, vui lòng gọi trực tiếp 114 / 115."*
* `rejectOutside = false` → giữ hành vi cũ: vẫn tiếp nhận, gắn cờ `isOutOfServiceArea`, báo Operator qua `ReceiveOutOfAreaAlert`.
* Sự cố do Operator tạo (`POST /api/incidents/operator`, gọi điện / bộ đàm) **không bị chặn**.

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Xử lý response 422 + `errorCode = "OUT_OF_SERVICE_AREA"` khi gửi SOS: hiện modal báo ngoài khu vực bằng `message` của server + nút gọi 114 / 115 | Web citizen (`SosModal.tsx`), mobile citizen | Web hiện đã tự chặn ở client (`SosModal.tsx` ~dòng 475–495); vẫn cần xử lý 422 vì tọa độ client có thể lệch với server |
| **Mobile:** nối nút SOS với API thật (upload ảnh `POST /api/media/upload` → `POST /api/incidents`). Trước khi gửi gọi `GET /api/settings/service-area` (không cần đăng nhập) để kiểm tra sớm; nếu `enabled && rejectOutside` mà ngoài bán kính thì hiện thông báo *"Emergency SOS is only available within High-Tech Park"* (DS-02) | Mobile citizen (`HomeScreen.tsx`, `MediaReportModal.tsx`) | Hiện `handleSosTriggered` chỉ mở `SosSuccessModal`, chưa gọi API |
| Admin: thêm công tắc **"Từ chối SOS ngoài khu vực"** = `rejectOutside` trong form `PUT /api/settings/service-area` | Web Admin — Settings (Service area) | Tắt = chỉ gắn cờ và cảnh báo Operator |
| TypeScript: thêm `rejectOutside: boolean` vào `ServiceAreaDto`; thêm `OUT_OF_SERVICE_AREA` vào danh sách mã lỗi | Web + mobile | |

## 23. Cập nhật 04/11/2026: mã trạm (Station Code) và chặn trùng tên / mã trạm

Backend: trạm có thêm `code` (VD `ST-001`), duy nhất trong các trạm chưa xóa, lưu chữ in hoa. Migration `Station_Code` tự gán `ST-001`, `ST-002`… cho trạm đang có (theo thứ tự tạo).

* `GET /api/stations`, `GET /api/stations/{id}`: response có thêm `code`.
* `POST /api/stations`: `code` **tùy chọn** — bỏ trống thì backend tự sinh `ST-xxx` nhỏ nhất chưa dùng. Định dạng 2–20 ký tự `[A-Za-z0-9_-]`, không bắt đầu bằng `-` / `_`; không phân biệt hoa thường.
* `PUT /api/stations/{id}`: `code` tùy chọn — bỏ trống thì giữ mã cũ.
* Trùng mã → **400**, `message` *"Mã trạm "ST-001" đã tồn tại trong hệ thống."* / *"Station code "ST-001" already exists in the system."*
* Trùng tên → **400**, `message` *"Tên trạm "…" đã tồn tại trong hệ thống."* (trước đây trả 500).
* Trạm đã xóa không giữ chỗ tên / mã: có thể tạo lại trạm cùng tên hoặc mã.

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Form tạo / sửa trạm: thêm ô **"Mã trạm"** (placeholder "Để trống để tự sinh"), validate client cùng regex `^[A-Za-z0-9][A-Za-z0-9_-]{1,19}$` | Web Admin — Stations (`StationFormDrawer.tsx`) | Khi lưu lỗi 400 hiện toast bằng `message` của server (kịch bản DS-06) |
| Bảng trạm: thêm cột **Mã** và cho tìm kiếm theo mã | Web Admin — Stations (`StationsTable.tsx`) | |
| Hiện mã trạm cạnh tên ở các chỗ chọn trạm (giao Operator phụ trách, thêm xe, thêm nhân viên) | Web Admin / Operator | Tùy chọn |
| TypeScript: thêm `code: string` vào `Station` type; `code?: string` vào payload tạo / sửa | Web | |

## 24. Cập nhật 04/11/2026: leo thang điểm nghẽn tê liệt (Blocked) chưa có đội giải tỏa

Backend: `EscalationWorker` (30 giây / lần) quét thêm điểm nghẽn `congestionLevel = Blocked`, `status = Active` (chưa giao đội), chưa hết hạn, đã quá ngưỡng chờ (dùng chung ngưỡng sự cố: `dayThresholdMinutes` / `nightThresholdMinutes` trong `/api/settings/escalation`, mặc định 5 / 2.5 phút). Mỗi điểm nghẽn leo thang **tối đa 1 lần**.

Khi leo thang:
* SignalR mới trên `/hubs/incidents`: **`ReceiveTrafficHotspotEscalation`** (payload `TrafficHotspotResponseDto`) → Operator trạm phụ trách + Admin (điểm nghẽn chưa có trạm → mọi Operator).
* Notification `type = Escalation`, `highPriority = true` (push có còi), tiêu đề "ĐIỂM NGHẼN TÊ LIỆT CHƯA CÓ ĐỘI GIẢI TỎA", `data.trafficHotspotId`.
* `TrafficHotspotResponseDto` có thêm **`escalatedAt`** (null = chưa leo thang) ở mọi API / event điểm nghẽn.
* System audit: `SystemAuditAction.TrafficEscalated` (14).

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Lắng nghe `ReceiveTrafficHotspotEscalation`: bíp + toast đỏ "Điểm nghẽn tê liệt chưa có đội giải tỏa", bấm vào thì mở popup điểm nghẽn trên Live Map (có nút giao đội) | Web Operator (`DispatchContext.tsx`, Live Map) | Giống cảnh báo leo thang sự cố cấp 1 (`playPriorityBeep`) |
| Marker điểm nghẽn có `escalatedAt != null` và còn `Active`: viền đỏ nhấp nháy / badge "Quá hạn" | Web Operator — Live Map | Hết nhấp nháy khi chuyển `Assigned` |
| Chạm notification có `data.trafficHotspotId` → mở điểm nghẽn | Web + mobile (Operator / Admin) | |
| Trang audit hệ thống: nhãn cho `TrafficEscalated` (vi "Leo thang điểm nghẽn" / en "Traffic hotspot escalated") | Web Admin — Audit trail | |
| TypeScript: `escalatedAt?: string` trong `TrafficHotspot` type; thêm event vào `HubEvents` | Web | |

## 25. Cập nhật 04/11/2026: quản lý thiết bị cứu hộ (Equipment)

Backend: module mới `api/equipment` (Phiếu đăng ký §3.2.c — thiết bị cứu hộ, trạng thái Available / Maintenance). Migration `Equipment` tạo bảng mới.

| Endpoint | Quyền | Ghi chú |
|---|---|---|
| `GET /api/equipment?stationId&rescueUnitId&status&category` | Admin, Operator, RescueStaff | Operator / Staff bỏ trống `stationId` → tự lấy trạm mình; hỏi trạm khác → 403 |
| `GET /api/equipment/{id}` | Admin, Operator, RescueStaff | Trạm khác → 403 |
| `POST /api/equipment` | Admin, Operator (trạm mình) | Body: `name` (≤200), `category`, `quantity` (1–1000), `stationId`, `rescueUnitId?` (xe cùng trạm), `notes?` (≤500). Tạo ra luôn `Available` |
| `PUT /api/equipment/{id}` | Admin, Operator (trạm mình) | Cùng body; chỉ Admin được đổi `stationId` |
| `PUT /api/equipment/{id}/status` | Admin, Operator, RescueStaff (trạm mình) | Body `{ status, note? }`. Chuyển `Maintenance` bắt buộc `note` ≥ 5 ký tự (lý do hỏng / bảo trì); về `Available` thì xóa ghi chú |
| `DELETE /api/equipment/{id}` | Admin, Operator (trạm mình) | Xóa mềm |

Response `EquipmentDto`: `id, name, category, status, quantity, stationId, stationName, rescueUnitId, rescueUnitPlate, notes, statusNote, statusChangedAt, createdAt, updatedAt`.
Enum: `EquipmentCategory { FireFighting, Medical, Rescue, Protective, Communication, Other }`, `EquipmentStatus { Available, Maintenance }` (JSON dạng chuỗi).
Mọi thao tác ghi system audit với `entityType = "Equipment"` (Created / Updated / StatusChanged / Deleted).

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Trang **"Thiết bị"**: bảng (tên, nhóm, số lượng, trạm, xe, trạng thái, ghi chú bảo trì), lọc theo trạm / nhóm / trạng thái, nút thêm / sửa / xóa, nút đổi trạng thái (Maintenance hỏi lý do) | Web Admin (menu mới), Web Operator (trạm mình) | Ô chọn xe chỉ hiện xe của trạm đã chọn |
| Thay `mockEquipmentList` bằng `GET /api/equipment` (trạm mình); nút **"Báo hỏng"** → `PUT /status` với `Maintenance` + lý do | Web `/staff` (`StaffEquipmentView.tsx`), mobile staff (`MedicalEquipmentModal.tsx`) | Có thể lọc `rescueUnitId` = xe của tổ để hiện "thiết bị trên xe" |
| Trang audit hệ thống: nhãn cho `entityType = Equipment` | Web Admin — Audit trail | |
| TypeScript: type `Equipment`, enum `EquipmentCategory`, `EquipmentStatus` | Web + mobile | |

## 26. Cập nhật 04/11/2026: tổ nhiều xe; nghiệm thu theo tổ, bắt buộc chữ ký đại diện (SR-02)

### 26.1. Một tổ phụ trách nhiều xe

Backend: quan hệ tổ – xe đổi từ 1–1 sang **1–nhiều** (mỗi xe thuộc tối đa 1 tổ, một tổ có nhiều xe). Migration `Team_Vehicles_And_Team_Completion` giữ nguyên liên kết đang có.

* `StationTeamDto` (`GET /api/stations/{id}/teams`, tạo / sửa tổ): thêm **`rescueUnitIds: string[]`**, **`rescueUnitPlates: string[]`**. `rescueUnitId` / `rescueUnitPlate` cũ vẫn trả (xe đầu tiên) để màn hình cũ không vỡ — sẽ bỏ sau.
* `POST /api/stations/{id}/teams`, `PUT /api/stations/{id}/teams/{teamId}`: gửi **`rescueUnitIds`** (danh sách). Không gửi `rescueUnitIds` thì backend dùng `rescueUnitId` cũ (một xe). Xe khác trạm → 400; xe đã thuộc tổ khác → 409 *"Xe {biển số} đã có {tổ} phụ trách."*
* `GET /api/users/my-team`: thêm `myTeamRescueUnitIds`, `myTeamRescueUnitPlates`; `myTeamRescueUnitId` / `myTeamRescueUnitPlate` cũ = xe đầu tiên.

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Form tổ: đổi ô chọn **một xe** thành **chọn nhiều xe** (multi-select), gửi `rescueUnitIds` | Web Operator — Station Teams (`TeamFormDrawer.tsx`), Web Admin — Stations | Ẩn xe đã thuộc tổ khác hoặc hiện tên tổ đó |
| Thẻ tổ / danh sách tổ: hiện tất cả biển số trong `rescueUnitPlates` | `TeamCard.tsx`, `DispatchTeamLabel.tsx` | |
| Staff: hiện các xe của tổ mình (`myTeamRescueUnitPlates`) | Web `/staff`, mobile staff | |
| TypeScript: `rescueUnitIds: string[]`, `rescueUnitPlates: string[]` trong `StationTeam`; `rescueUnitIds?: string[]` trong payload | Web + mobile | |

### 26.2. Nghiệm thu theo tổ, bắt buộc chữ ký đại diện

Luồng `POST /api/dispatch/assignments/{id}/resolve` (gọi trên **bất kỳ** lượt điều phối nào của tổ trong sự cố):
1. Xử lý xong, **một thành viên bất kỳ của tổ** (đại diện) chụp ảnh hiện trường và ký xác nhận rồi nộp.
2. Backend tạo **một báo cáo nghiệm thu cho tổ** và hoàn tất **mọi xe của tổ đang làm sự cố này** — không phân biệt xe đã tới hiện trường hay chưa. Mỗi xe phát `ReceiveAssignmentStatus` (`Completed`), xe vào hồi sức (CoolDown).
3. Các thành viên còn lại của tổ nhận push **"TỔ ĐÃ NGHIỆM THU NHIỆM VỤ"** (`type = StatusUpdate`, `incidentId`).
4. Thành viên khác bấm nộp sau (trên bất kỳ xe nào của tổ) → **409** *"Nhiệm vụ này đã được một thành viên trong tổ nghiệm thu. Không cần nộp lại."*
5. **Nhiều tổ cùng hiện trường:** mỗi tổ tự nộp một lần. Tổ nộp trước chỉ hoàn tất xe của tổ mình; `message` liệt kê xe còn chờ, vd *"Nghiệm thu thành công cho xe 51A-001, 51A-002. Sự cố vẫn mở, chờ tổ của các xe còn lại chụp ảnh và ký nghiệm thu: 51A-003."*. Sự cố chỉ `Completed` khi tổ cuối cùng nộp. Thành viên tổ này không nộp thay tổ khác (403).
6. Xe chưa gán tổ: nghiệm thu riêng xe đó (nhân viên trạm của xe nộp). Operator / Admin vẫn nộp thay được (ghi audit).
7. Không còn yêu cầu xe phải xác nhận OnScene trước khi nghiệm thu.

Thay đổi API:
* `signatureUrl` **bắt buộc** — URL ảnh chữ ký đã upload qua `POST /api/media/upload`. Thiếu → 400 *"Cần chữ ký xác nhận của thành viên tổ trước khi nộp báo cáo nghiệm thu."*; dataURL / link ngoài → 400 *"Ảnh chữ ký không hợp lệ…"*.
* Người ký = tài khoản nộp báo cáo (không có trường `signerName`).
* `completionReport` trong `DispatchAssignmentResponseDto`: thêm `stationTeamId`, `stationTeamName`, `signatureUrl`, `signerName`, `signedAt`. Các xe cùng tổ trả **cùng một** `completionReport.id`.

| Việc | Màn hình | Ghi chú |
|---|---|---|
| Màn nghiệm thu: ghi rõ "Nghiệm thu cho cả tổ {tên tổ} — các xe: …". Bắt buộc ký trước khi bấm nộp. Khi nộp: `signatureDataUrl` → `Blob` PNG → `POST /api/media/upload` (multipart, field `file`) → lấy `data.url` gửi vào `signatureUrl` | Web `/staff` (`StaffClosureReportModal.tsx` ~dòng 230, `dispatchService.resolveAssignment`) | Hiện modal giữ `signatureDataUrl` ở client, không gửi lên server |
| Mobile staff: thêm khung ký (vd `react-native-signature-canvas`), upload PNG như trên | Mobile staff | Chưa có khung ký — **không có thì staff mobile không nghiệm thu được** |
| Khi nhận `ReceiveAssignmentStatus` (`Completed`) cho xe của tổ mình hoặc push "TỔ ĐÃ NGHIỆM THU NHIỆM VỤ": đóng màn nhiệm vụ / nghiệm thu đang mở, chuyển sang lịch sử | Web `/staff`, mobile staff | Một tổ nhiều xe → nhận nhiều event, xử lý idempotent |
| Xử lý 409 khi nộp: hiện thông báo của server rồi làm mới `GET /api/dispatch/my-assignments` | Web `/staff`, mobile staff | |
| Chi tiết sự cố (Operator): nhóm các xe theo `completionReport.stationTeamName`, hiện ảnh, chữ ký, người ký, thời điểm ký; xe chưa nghiệm thu đánh dấu "Chờ tổ nghiệm thu" | Web Operator | |
| TypeScript: `signatureUrl: string` (bắt buộc) trong payload resolve; thêm các trường mới vào `CompletionReport` type | Web + mobile | |

## 27. Cập nhật 05/11/2026: backend deploy lên Render (demo)

Hướng dẫn backend: `DEPLOY_RENDER.md`. Việc phía FE / mobile:

| Việc | Ghi chú |
|---|---|
| Đổi base URL API và SignalR sang `https://<tên-service>.onrender.com` (REST `/api/...`, hub `/hubs/incidents`, `/hubs/tracking`) qua biến môi trường build (web: biến `VITE_*` / `.env.production`; mobile: cấu hình EAS / `app.config`) | Không hard-code URL |
| Báo backend domain web thật (ví dụ `https://<tên>.vercel.app`) để thêm vào `Cors__AllowedOrigins` | Thiếu → trình duyệt chặn CORS, SignalR không kết nối |
| Google Sign-In: thêm domain web vào Authorized JavaScript origins của OAuth client | |
| Gói free của Render ngủ sau ~15 phút: request đầu tiên có thể mất 30–60 s. Nên hiện trạng thái "Đang kết nối máy chủ…" thay vì báo lỗi ngay, và để SignalR tự reconnect (`withAutomaticReconnect`) | |
| Trên Render không chạy YOLO: `trafficJamStatus` có thể chỉ là `Suspected` / `NoEvidence` / `Unverified` từ Qwen, không có `Disputed` | Không cần sửa code, chỉ lưu ý khi demo |

## 28. Cập nhật 05/11/2026: tạo lại xe / tài khoản trùng biển số hoặc email của bản đã xóa

Sửa lỗi 500 khi tạo xe cùng biển số với xe đã xóa. Chỉ mục duy nhất `IX_RescueUnits_PlateNumber` và `IX_Users_Email` giờ bỏ qua bản ghi đã xóa mềm (giống tên / mã trạm ở mục 23), nên:

* Xóa xe rồi thêm lại cùng biển số → 201.
* Xóa tài khoản rồi Admin tạo lại / người dân đăng ký lại cùng email → thành công. Tài khoản mới là tài khoản khác (Id mới); lịch sử sự cố, audit của tài khoản cũ vẫn gắn với tài khoản cũ.
* Trùng với bản ghi **đang hoạt động** vẫn trả 400 như trước.
* Mới: nếu hai request tạo cùng biển số / email gần như cùng lúc, request thứ hai nhận **409 `CONFLICT`** với `message` song ngữ ("Biển số xe đã tồn tại trong hệ thống." / "Email này đã được sử dụng trong hệ thống."), thay vì 500. FE chỉ cần hiển thị `message`.


## 29. Cập nhật 05/11/2026: nhiệm vụ chỉ hiện cho tổ được giao (không còn hiện cho cả trạm)

Lỗi cũ: Operator điều xe của tổ 1 nhưng tổ 2, tổ 3 cùng trạm vẫn thấy nhiệm vụ, nhận còi hú và bấm cập nhật được.

Quy tắc mới (backend đã áp dụng):

| Xe được giao | Ai thấy / nhận push + SignalR / được cập nhật, từ chối, nghiệm thu |
|---|---|
| Xe có tổ phụ trách | Chỉ thành viên tổ đó |
| Xe chưa gán tổ | Mọi nhân viên cứu hộ của trạm (như trước) |

Nhân viên chưa vào tổ nào chỉ thấy nhiệm vụ của xe chưa gán tổ. Operator, Admin không đổi.

Mobile cần biết:

* `GET /api/dispatch/my-assignments` chỉ trả nhiệm vụ của tổ mình. Không cần lọc thêm ở app.
* Các sự kiện `ReceiveJobAssigned`, `ReceiveAssignmentStatus`, `ReceiveFieldRequest`, `ReceiveIncidentSupplement`, `ReceiveTrafficTaskAssigned` giờ gửi theo từng người của tổ, không gửi cả nhóm trạm. Tên sự kiện và payload không đổi, app không phải sửa code đăng ký.
* Người tổ khác gọi `PUT .../status`, `POST .../reject`, `POST .../resolve`, xem chi tiết sự cố, xem số điện thoại, tạo / hủy yêu cầu hiện trường → **403** với `message` song ngữ ("Nhiệm vụ của xe {biển số} do tổ khác phụ trách."). App hiển thị `message`.
* **Tiến độ theo tổ:** một thành viên bấm Accepted / EnRoute / OnScene thì mọi xe của tổ đang làm cùng sự cố (đang cùng trạng thái) chuyển theo. Mỗi xe phát một `ReceiveAssignmentStatus` tới cả tổ. Các thành viên khác chỉ cần nghe sự kiện này để cập nhật màn hình, không phải bấm lại. Nghiệm thu đã theo tổ từ mục 26.
* `FieldRequestDto` có thêm `unitTeamId` (null nếu xe chưa gán tổ).

## 30. Cập nhật 06/11/2026: SOS báo "Invalid incident report data" trên Render; 403 trên trang người dân

* Backend: khi Render có `Cloudinary__CloudName` nhưng thiếu hoặc sai `ApiKey`/`ApiSecret`, upload trả URL ảnh mẫu (`images.unsplash.com`) nhưng validator lại từ chối URL đó, nên SOS trả 400. Đã sửa ở backend để hai bên dùng chung một điều kiện. Web không phải đổi gì.
* Web (trang người dân, `SosModal.tsx` và `CitizenLiveTrackingMapModal.tsx`): đang gọi `GET /api/rescue-units`, mà API này chỉ dành cho Admin/Operator, nên Console báo 403 liên tục. Lỗi này không làm hỏng việc gửi SOS. Cần bỏ lời gọi này khi user là Citizen. Muốn hiện vị trí xe đang tới thì dùng `GET /api/dispatch/tracking/incident/{incidentId}`. Console còn có một request `...eports?pageSize=5` cũng bị 403 trên trang người dân, cần kiểm tra endpoint đó có cho phép Citizen hay không.

## 31. Cập nhật 09/11/2026: danh mục loại sự cố / loại xe, loại "Khác", AI tự điều phối (web + mobile làm như nhau)

Áp dụng cho **cả web lẫn mobile**: mọi màn hình nêu dưới đây, nền tảng nào có thì làm ở nền tảng đó.

### A. Danh mục: bỏ danh sách viết cứng trong app, lấy từ API
| API | Quyền | Ghi chú |
|---|---|---|
| `GET /api/incident-types` | Công khai (khách cũng gọi được) | Danh sách loại sự cố đang dùng, kèm `unitRules`. Admin thêm `?includeInactive=true` để thấy cả loại đã ẩn |
| `GET /api/rescue-unit-types` | Đăng nhập | Danh sách loại xe. Admin thêm `?includeInactive=true` |

Mỗi phần tử có `code`, `nameVi`, `nameEn`, `name` (theo `Accept-Language`), `icon`, `color`, `isSystem`, `isActive`, `displayOrder`. Loại sự cố có thêm `category` (`FireExplosion` / `TrafficAccident` / `Other`), `aiRecognizable` và `unitRules`.

- **JSON không đổi với loại cũ:** `unitType` vẫn là chuỗi `"Ambulance"`, `"FireTruck"`... nhưng giờ có thể là mã mới do Admin thêm (ví dụ `"WaterTanker"`). App không được giả định chỉ có 6 loại; tên hiển thị lấy từ danh mục theo `code`.
- Áp dụng ở mọi dropdown, bộ lọc, nhãn loại: form SOS, Operator tạo / xác minh sự cố, quản lý xe, quản lý tổ, yêu cầu chi viện (`requestedUnitType`), danh sách nhiệm vụ, dashboard.

### B. Màn hình Admin (mới)
| Màn hình | API |
|---|---|
| Loại xe | `POST /api/rescue-unit-types` body `{ code, nameVi, nameEn, description?, icon?, color?, isActive, displayOrder }`; `PUT /api/rescue-unit-types/{id}` (cùng body, `code` bị bỏ qua); `DELETE /api/rescue-unit-types/{id}`. Loại hệ thống → 400; loại đang được dùng → 409, gợi ý "Ẩn" (`isActive = false`) |
| Loại sự cố | `POST/PUT/DELETE /api/incident-types[/{id}]`, body thêm `category` (`FireExplosion` / `TrafficAccident` / `Other`, mặc định `Other`). Loại hệ thống không đổi được `category` |
| Quy tắc loại xe (tab "Xe tương ứng" của loại sự cố) | `PUT /api/incident-types/{id}/unit-rules` body `{ rules: [{ unitTypeCode, minSeverity: "Level1".."Level3", quantity: 1..5, priority }] }` (thay toàn bộ). Danh sách rỗng = không lọc loại xe |
| Cài đặt → Điều phối | `GET/PUT /api/settings/dispatch` có thêm `autoDispatchEnabled` (mặc định `false`), `autoDispatchMinConfidence` (0.5–1, mặc định 0.90), `autoDispatchDuplicateRadiusMeters` (50–5000, mặc định 500), `autoDispatchDuplicateWindowMinutes` (1–240, mặc định 30) |

`code` chỉ gồm chữ cái không dấu, số, `_`, bắt đầu bằng chữ cái, tối đa 50 ký tự; không đổi được sau khi tạo.

### C. Form SOS (người dân)
- Gửi `incidentTypeCode` (mã từ `GET /api/incident-types`) thay cho `reportedEventType`. `reportedEventType` vẫn nhận `FireExplosion` / `TrafficAccident` / `Other`.
- Khi chọn loại thuộc nhóm `Other`, hiện gợi ý *"Trung tâm sẽ đánh giá thủ công"* và khuyến khích ghi mô tả. Loại nhóm Khác không bao giờ được AI tự điều phối.
- Mã không có trong danh mục hoặc đã ẩn → 400, hiển thị `message`.

### D. Operator: tạo / xác minh / đổi mức độ
- `POST /api/incidents/operator` thêm `incidentTypeCode` (tùy chọn); `eventType` nhận thêm `Other`.
- `PUT /api/incidents/{id}/verify` thêm `confirmedIncidentTypeCode` (tùy chọn); `confirmedEventType` nhận thêm `Other`.
- Đổi mức độ sau xác minh (`ChangeSeverityDto`) thêm `newIncidentTypeCode`; `newEventType` nhận thêm `Other`.
- `IncidentResponseDto` có thêm `incidentTypeCode`, `reportedIncidentTypeCode`, `autoDispatchState` (`None` / `Dispatched` / `Skipped`), `autoDispatchNote` (song ngữ), `suspectedDuplicateOfIncidentId`. `aiClassification.confidenceSource`: `logprob` / `logprob-consensus` là độ tin cậy đo thật; `heuristic` / `self-reported` chỉ để tham khảo.

### E. AI tự điều phối (Operator / Admin)
- Khi bật, sự cố cháy nổ / tai nạn Level 1–3 mà TriageVL có độ tin cậy ≥ ngưỡng sẽ được hệ thống tự xác minh và điều xe theo quy tắc loại xe (Level 1–2: 1 xe; Level 3: theo số lượng quy tắc, tối đa 5). Lệnh giao xe vẫn đi qua các sự kiện cũ (`ReceiveJobAssigned`...); đội cứu hộ không cần đổi gì.
- SignalR mới **`ReceiveAutoDispatched`** (Operator trạm phụ trách + Admin), payload `{ incidentId, responsibleStationId, state, note, confidence, plates, suspectedDuplicateOfIncidentId, at }`. Kèm thông báo `ReceiveNotification` ưu tiên cao.
- Hiển thị:
  - `autoDispatchState = Dispatched`: nhãn **"AI tự điều phối"**, kèm % độ tin cậy và biển số xe. Operator vẫn hủy / đổi xe bằng API sẵn có.
  - `Skipped`: hiện `autoDispatchNote`. Nếu có `suspectedDuplicateOfIncidentId` thì hiện cờ **"Nghi trùng với sự cố #..."**, bấm để mở sự cố kia, rồi Operator chọn gộp (confirm-duplicate) hoặc điều thêm xe.
- Đội cứu hộ: nhiệm vụ do AI giao có `assignedByUserId = null` → hiện nhãn "AI tự điều phối".

### F. Dashboard / báo cáo
- Thống kê theo loại sự cố và loại xe động (theo danh mục), không cố định 2 hay 6 loại.
- Có thể thống kê tỷ lệ tự điều phối từ `autoDispatchState` của sự cố.

## 32. Cập nhật 10/11/2026: Admin cấu hình kế hoạch điều xe theo từng mức độ (thay "unit-rules" ở mục 31)

Admin cấu hình cho mỗi loại sự cố: **Level 1 / Level 2 / Level 3 điều loại xe nào, mỗi loại bao nhiêu chiếc** (tổng mỗi mức ≤ 5). Web + mobile làm như nhau.

**Thay đổi API so với mục 31:**
- Bỏ `PUT /api/incident-types/{id}/unit-rules`, thay bằng **`PUT /api/incident-types/{id}/dispatch-plan`** (Admin):
```json
{
  "levels": [
    { "severity": "Level1", "units": [ { "unitTypeCode": "FireTruck", "quantity": 1 } ] },
    { "severity": "Level2", "units": [ { "unitTypeCode": "FireTruck", "quantity": 2 } ] },
    { "severity": "Level3", "units": [
        { "unitTypeCode": "FireTruck", "quantity": 2 },
        { "unitTypeCode": "LadderTruck", "quantity": 1 },
        { "unitTypeCode": "Ambulance", "quantity": 1 } ] }
  ]
}
```
  - Thứ tự trong `units` là thứ tự ưu tiên khi thiếu xe. Có thể gửi `priority` riêng.
  - Mức không gửi hoặc `units` rỗng nghĩa là chưa cấu hình mức đó; hệ thống dùng mức thấp hơn gần nhất đã cấu hình.
  - Lỗi 400 (`message` song ngữ) khi:
    - loại xe không có trong danh mục;
    - `quantity` ngoài 1–5;
    - một loại xe lặp lại trong cùng mức;
    - tổng một mức > 5;
    - mức lặp lại hoặc không phải Level1–3.
- `IncidentTypeDto.unitRules` đổi thành **`dispatchPlan`**: luôn đủ 3 phần tử Level1, Level2, Level3, mỗi phần tử `{ severity, totalUnits, units: [{ unitTypeCode, unitTypeName, quantity, priority }] }`. Mức chưa cấu hình có `units` rỗng và `totalUnits = 0`.

**Ảnh hưởng nghiệp vụ:**
- Gợi ý xe chỉ lấy các loại xe trong kế hoạch của mức độ sự cố.
- Số xe chuẩn BR-14 của Level 1–2 = `totalUnits` của mức đó. Điều thêm quá số này phải `allowExtraUnits` + lý do như cũ. Level 3 vẫn tối đa 5. Loại chưa cấu hình kế hoạch dùng giới hạn cũ (Level 1–2: 1 xe, Level 3: 5 xe).
- AI tự điều phối điều đúng số xe theo kế hoạch. Thiếu xe thì vẫn điều phần có được, và `autoDispatchNote` báo "tự điều phối một phần", để Operator bổ sung.
- Loại chi tiết thuộc nhóm Khác chưa có kế hoạch riêng sẽ dùng kế hoạch của loại "Khác" chung (nếu Admin đã cấu hình).

**Màn hình Admin gợi ý:** tab "Kế hoạch điều xe" trong chi tiết loại sự cố, gồm 3 khối Level 1 / 2 / 3. Mỗi khối là danh sách dòng "loại xe (dropdown từ `GET /api/rescue-unit-types`) × số lượng", kéo thả để đổi ưu tiên, hiện tổng số xe (tối đa 5).

**Kế hoạch mặc định (seed):**
| Loại | Level 1 | Level 2 | Level 3 |
|---|---|---|---|
| Cháy nổ | 1 xe chữa cháy | 2 xe chữa cháy | 2 chữa cháy + 1 xe thang + 1 cứu hộ hạng nặng + 1 cấp cứu |
| Tai nạn giao thông | 1 cấp cứu | 1 cấp cứu + 1 cứu hộ hạng nặng | 2 cấp cứu + 1 cứu hộ hạng nặng + 1 chữa cháy |
| Đuối nước / ngập | 1 xuồng | 1 xuồng + 1 cấp cứu | 2 xuồng + 1 cấp cứu |
| Khác | chưa cấu hình | | |

## 33. Cập nhật 12/11/2026: PostGIS + ranh giới khu vực phục vụ dạng đa giác

Backend đã dùng **PostGIS**:
- Sự cố, xe, trạm, điểm nghẽn có cột `geography(Point, 4326)` tự sinh từ vĩ độ / kinh độ, kèm chỉ mục GiST.
- Gom báo cáo trùng và nghi trùng dùng `ST_DWithin`.
- Gợi ý xe tính khoảng cách bằng `ST_Distance`.

API trả về không đổi (vẫn `latitude` / `longitude`).

**Việc cho web (màn Admin → Cài đặt → Khu vực phục vụ):** `GET/PUT /api/settings/service-area` có thêm trường tùy chọn **`boundaryGeoJson`**. Đây là chuỗi GeoJSON `Polygon` / `MultiPolygon`, tọa độ `[kinh độ, vĩ độ]`, ví dụ:
```json
{"type":"Polygon","coordinates":[[[106.79,10.83],[106.82,10.83],[106.82,10.86],[106.79,10.86],[106.79,10.83]]]}
```
- Có `boundaryGeoJson` thì SOS được kiểm tra trong / ngoài theo **đa giác**. Khoảng cách ngoài vùng tính bằng PostGIS; ngoài vùng vẫn trả 422 như cũ. Không có thì dùng tâm + bán kính như trước.
- Gợi ý màn hình: vẽ đa giác trên Mapbox (mapbox-gl-draw) rồi gửi `JSON.stringify(feature.geometry)`; hiển thị lại đa giác khi đọc cài đặt.
- GeoJSON không phải đa giác hợp lệ → 400.

## 34. Cập nhật 17/11/2026: giao sự cố theo tổ (không giao theo xe) + sửa vị trí SOS bị ghi đè

Backend đổi cách điều phối: **sự cố được giao cho tổ**, xe chỉ là phương tiện tổ mang theo. Web và mobile làm như nhau.

**Quy tắc backend đã áp dụng:**
- Chức năng của tổ = các loại xe tổ phụ trách (VD tổ có xe chữa cháy + xe cấp cứu thì có hai chức năng).
- Chỉ tổ có **ít nhất một nhân viên cứu hộ đang hoạt động** và có xe đúng chức năng đang `Available` mới được gợi ý / giao.
- **Xe chưa gán tổ không điều phối được nữa** (400). Operator phải gán xe vào tổ có nhân viên trước. Dữ liệu seed chưa có tổ nào, nên môi trường mới phải tạo tổ trước khi thử điều phối.
- Mỗi tổ chỉ đảm nhận **một chức năng (một xe)** trong một sự cố. Chọn hai xe cùng tổ → 400.
- Tổ đang có lượt điều phối chạy, hoặc có xe đang đi / ở hiện trường / quay về trạm → coi là **bận**, giao thêm → 409.
- Kế hoạch điều phối theo mức (mục 32) giữ nguyên API, nhưng **`quantity` nay là số tổ** của chức năng đó (mỗi tổ mang một xe). Ví dụ Cháy L2: `FireTruck × 2` = 2 tổ chữa cháy. Màn Admin nên đổi nhãn "Số xe" → "Số tổ".
- AI tự điều phối chọn các tổ khác nhau theo kế hoạch.

**Thay đổi API:**
- `GET /api/dispatch/recommend`: mỗi dòng = một tổ + xe gần nhất của tổ cho một chức năng. Trường mới: `stationTeamId`, `stationTeamName`, `teamStaffCount`. Một tổ có hai chức năng phù hợp sẽ có hai dòng (FE nên gom theo `stationTeamId`, cho chọn một chức năng mỗi tổ).
- `POST /api/dispatch/assign`: thêm `teams: [{ teamId, unitType? }]`. Backend tự chọn xe sẵn sàng gần nhất đúng `unitType` của tổ; bỏ `unitType` thì lấy loại xe đầu tiên của tổ khớp kế hoạch. `rescueUnitIds` cũ vẫn dùng được (xe phải thuộc tổ hợp lệ).
- Lượt điều phối (`DispatchAssignmentResponseDto`) có thêm `stationTeamId`, `stationTeamName`: hiển thị "Tổ A (xe 51A-001.14)" thay vì chỉ biển số.
- `GET /api/stations/{id}/teams`: thêm `functions` (danh sách loại xe) và `canBeAssigned` (có staff đang hoạt động + có xe).

**Việc cho web (Operator):**
- Màn điều phối: danh sách gợi ý hiển thị theo tổ (tên tổ, số nhân viên, chức năng, xe, ETA). Nút "Giao" gửi `teams`.
- Hiện thông báo lỗi backend trả về (tổ không có staff / tổ đang bận / xe chưa thuộc tổ).
- Màn quản lý tổ: hiện `functions` dạng nhãn, cảnh báo khi `canBeAssigned = false` ("Tổ chưa có nhân viên" / "Tổ chưa có xe").
- Bản đồ / chi tiết sự cố: các lượt điều phối hiển thị tên tổ.

**Việc cho mobile (Rescue Staff):** thẻ nhiệm vụ hiện tên tổ (`stationTeamName`) cạnh biển số xe. Phạm vi thấy nhiệm vụ không đổi (mục 29).

**Sửa lỗi web: SOS bị đặt sai vị trí (điều xe tới chỗ khác chỗ sự cố)**

Backend luôn điều xe và tính ETA tới đúng tọa độ `latitude/longitude` của sự cố. Lỗi nằm ở `src/components/citizen/SosModal.tsx` (khoảng dòng 440–452): khi bấm gửi, web **luôn** forward-geocode chuỗi địa chỉ rồi **ghi đè** tọa độ người dùng đã ghim / GPS. Kết quả geocode thường là tâm con đường hoặc phường, nên sự cố bị lệch.

Cách sửa:
- Bỏ bước "Always geocode typed address". Gửi đúng tọa độ ghim trên bản đồ (hoặc GPS nếu chưa ghim).
- Chỉ forward-geocode khi người dùng **tự gõ địa chỉ mới** mà chưa ghim lại (VD theo cờ `addressEditedManually`), và nên cho xem điểm trên bản đồ để xác nhận trước khi gửi.
- Kéo ghim thì reverse-geocode để cập nhật ô địa chỉ, không làm ngược lại.

## 35. Cập nhật 17/11/2026: sửa 3 lỗi backend từ đợt test FE Operator (main @ 142940d)

**1. Xe kẹt trạng thái sau nghiệm thu: đã sửa ở backend, FE/mobile không phải đổi API.**
- GPS (`PUT /api/rescue-units/{id}/location`) nay chỉ ghi các cột vị trí, không còn ghi ngược trạng thái xe.
- Các lần đổi trạng thái xe trong luồng điều phối chỉ ghi Status / CoolDownUntil.
- **Gỡ kẹt:** xe đang Dispatched / OnScene / Returning mà **không còn lượt điều phối nào đang chạy** thì Operator đổi được sang Available / Maintenance / OutOfService qua `PUT /api/rescue-units/{id}/status`. Trước đây API trả lỗi "Xe đang thực hiện nhiệm vụ".
- Web: màn quản lý xe nên hiện nút "Đặt lại sẵn sàng" cho xe ở trạng thái nhiệm vụ. Bấm mà backend trả lỗi (xe còn nhiệm vụ thật) thì hiện thông báo lỗi.

**2. Thu hồi / từ chối lượt cuối nay tự xét sự cố.**

| Lượt cuối kết thúc bằng | Đã có tổ nghiệm thu | Kết quả |
|---|---|---|
| Thu hồi hoặc từ chối | Có | Sự cố **tự đóng (Completed)**. Kết luận lấy từ báo cáo nghiệm thu gần nhất; người dân nhận "Cứu hộ đã hoàn tất"; Operator/Admin nhận "SỰ CỐ ĐÃ TỰ ĐÓNG" |
| Thu hồi hoặc từ chối | Chưa | Sự cố về **Verified** (chờ giao tổ khác) |
| Còn tổ khác đang làm | | Giữ nguyên |

- Web: sau khi thu hồi, đọc `message` trả về ("Sự cố đã được đóng..." / "...đã trả về hàng chờ điều phối") và cập nhật sự cố theo `ReceiveIncidentUpdated`. Không cần nút đóng tay.
- Từ chối: thông báo gửi Operator có `data.incidentClosed = true` khi sự cố đã tự đóng.

**3. Lưu lý do AI không tự điều phối.**
- `AutoDispatchState` có thêm giá trị **`NotEligible` (3)**: AI đã xét nhưng sự cố không đủ điều kiện.
- Trường mới **`autoDispatchReasonCode`** trong sự cố và trong sự kiện `ReceiveAutoDispatched` (`reasonCode`). `autoDispatchNote` là câu mô tả song ngữ.

| Mã | Ý nghĩa |
|---|---|
| `below-threshold` | Độ tin cậy dưới ngưỡng |
| `confidence-not-measured` | Độ tin cậy chỉ ước lượng (không phải logprob) |
| `operator-handling` | Điều phối viên đang giữ ca lúc AI phân tích xong |
| `ai-failed` | Phân tích AI thất bại |
| `ai-type-mismatch` | Loại AI nhận diện khác loại sự cố |
| `type-not-ai-recognizable` | Không thuộc cháy nổ / tai nạn |
| `reporter-chose-other` | Người báo chọn "Khác" |
| `unclassified` | Chưa có Level 1–3 |
| `out-of-service-area` | Ngoài khu vực phục vụ |
| `linked-report` | Báo cáo đã gom vào sự cố khác |
| `suspected-duplicate`, `no-teams`, `assign-failed` | Đi cùng `Skipped` (như trước) |
| `partial` | Đi cùng `Dispatched`: chưa đủ số tổ theo kế hoạch |

- Web: với `NotEligible` chỉ hiện nhãn nhỏ trong chi tiết / danh sách sự cố (VD "AI không tự điều phối: độ tin cậy dưới ngưỡng" kèm `aiConfidence`). **Không bật toast / còi**: sự kiện này đến với hầu hết sự cố. Toast chỉ cho `Dispatched` và `Skipped` như cũ.
- Sự cố Operator đã xác minh trước khi AI xong, hoặc khi tắt tự điều phối, thì không lưu lý do (giữ `None`).

## 36. Cập nhật 17/11/2026: lịch sử báo cáo nghiệm thu

**Lỗi đã sửa:** `GET /api/dispatch/my-assignments` trước đây trả `completionReport = null` và `rescueUnit = null` cho mọi lượt, nên app không xem lại được báo cáo đã nộp. Nay đã trả đủ (báo cáo, ảnh, chữ ký, tổ, xe). App không phải đổi gì, chỉ hiển thị `completionReport` khi `status = Completed`.

**API mới**

| API | Quyền | Mô tả |
|---|---|---|
| `GET /api/dispatch/completion-reports` | RescueStaff, Operator, Admin | Lịch sử báo cáo nghiệm thu, mới nhất trước, phân trang |
| `GET /api/dispatch/completion-reports/{id}` | RescueStaff, Operator, Admin | Chi tiết một báo cáo. 403 nếu ngoài phạm vi, 404 nếu không có |

Query: `from`, `to` (thời điểm nộp, UTC), `stationId` (chỉ Admin), `teamId`, `incidentId`, `search` (nội dung xử lý, tiêu đề, địa chỉ), `pageIndex` (mặc định 1), `pageSize` (mặc định 20, tối đa 100).

Phạm vi xem:
- **Admin:** toàn bộ; lọc theo `stationId` nếu truyền.
- **Operator:** báo cáo của tổ / xe trạm mình, hoặc của sự cố trạm mình phụ trách. `stationId` truyền lên bị bỏ qua.
- **RescueStaff:** báo cáo của tổ mình, hoặc do chính mình nộp.
- **Citizen:** 403.

Mỗi phần tử gồm các trường của `CompletionReportDto` (`actionsSummary`, `victimsAssistedCount`, `equipmentUsed`, `evidenceMediaUrls`, `handover*`, `signatureUrl`, `signerName`, `signedAt`, `submittedAt`...), cộng thêm:
- **Sự cố:** `incidentId`, `incidentTitle`, `incidentAddress`, `incidentStatus`, `incidentSeverity`, `incidentClosedAt`.
- **Tổ / người nộp:** `stationId`, `stationName`, `stationTeamName`, `submittedByName`.
- **Xe:** `units[]` gồm `assignmentId`, `rescueUnitId`, `plateNumber`, `unitType`, `dispatchedAt`, `arrivedAt`, `completedAt`.

Gợi ý giao diện:
- **Mobile (nhân viên):** tab "Lịch sử nghiệm thu" gọi `completion-reports`. Bấm vào một dòng thì gọi `completion-reports/{id}` để xem ảnh hiện trường và chữ ký.
- **Web (Operator/Admin):** trang "Báo cáo nghiệm thu" có lọc ngày / tổ / tìm kiếm. Trong chi tiết sự cố có thể gọi `?incidentId=` để xem các báo cáo của sự cố đó.

## 37. Cập nhật 17/11/2026: `GET /api/incidents/my-reports` trả sự cố gốc

`MyReportDto` có thêm các trường:

| Trường | Ý nghĩa |
|---|---|
| `linkedToIncidentId` | Id sự cố gốc. Chỉ có khi `status = Linked`, hoặc `status = Cancelled` với `cancellationReason = Duplicate`; các ca khác là null. Cùng quy tắc với `IncidentResponseDto.linkedToIncidentId` |
| `linkedToIncidentTitle`, `linkedToIncidentAddress`, `linkedToIncidentStatus` | Tiêu đề, địa chỉ, trạng thái của sự cố gốc |

- Web/Mobile: có thể bỏ request phụ `GET /api/incidents/{id}` dùng để lấy bù thông tin cho các ca Linked / Duplicate. Dùng thẳng các trường trên để hiện "Đã gộp vào sự cố: {title}" và mở `linkedToIncidentId` khi bấm.
- Nên giữ request phụ làm dự phòng khi `linkedToIncidentId` có giá trị nhưng `linkedToIncidentTitle` là null (sự cố gốc đã bị xóa mềm).

## 38. Cập nhật 17/11/2026: mã hiển thị thay cho ID (Guid)

Backend vẫn dùng Guid làm khóa trong mọi API. Các mã dưới đây **chỉ để hiển thị và tìm kiếm**: không đưa vào URL / body request thay cho id.

**Mã mới backend trả về**

| Mã | Định dạng | Trường | Có trong |
|---|---|---|---|
| Mã sự cố | `SC-yyMMdd-NNNN`, VD `SC-261117-0042` (ngày báo theo giờ VN + số thứ tự toàn hệ thống) | `code` | `IncidentResponseDto` (REST + `ReceiveIncidentUpdated`), `MyReportDto`, lịch sử sự cố / báo cáo (`/api/reports/...`, CSV/PDF), `LinkedToIncidentDto` |
| | | `incidentCode` | `DispatchAssignmentResponseDto` (mọi API lượt điều phối, `my-assignments`, realtime nhiệm vụ), `CompletionReportHistoryItemDto`, `CitizenTrackingResponseDto`, `AuditTrailEntryDto`, `EscalationLogDto`, `EscalationAlertDto`, `BlockedNumberDto` |
| | | `linkedToIncidentCode` | `MyReportDto` (sự cố gốc khi bị gom / trùng) |
| Mã nhân sự | `NV-NNNN`; null với người dân | `staffCode` | `UserDto` (login / register / google: `data.user`), `UserResponseDto` (`/api/users/...`, profile), `StationTeamMemberDto` (`members[]` của tổ), `GET /api/users/my-team` (`myTeamMembers[]`, `teamMembers[]`, `stationOperator`), `GET /api/users/station/{id}/staff` |
| Mã trạm | `Station.Code`, VD `ST-001` (đã có từ trước) | `stationCode`, `stationName` | `StationTeamDto`, `GET /api/users/my-team` (`stationCode`, bổ sung 18/11) |

**Tìm kiếm theo mã**
- `GET /api/incidents?searchTerm=SC-261117-0042`
- `GET /api/reports/incidents?search=...`
- `GET /api/dispatch/completion-reports?search=...`
- Audit: `GET /api/audit-trail?incidentCode=SC-261117-0042`. Không phân biệt hoa thường; Admin không phải gõ Guid nữa. Từ 18/11 nhận cả **một phần mã** (VD `0042` hoặc `261117`): trả nhật ký của mọi sự cố có mã chứa chuỗi đó. Không khớp sự cố nào thì trả danh sách rỗng.

**Danh sách chỗ FE cần đổi (theo rà soát FE ngày 17/11)**

1. **Mã sự cố.** Thay `#{incidentId}` / `INC-{id.slice(0,8)}` bằng `code` / `incidentCode`:
   - **Staff (nhiệm vụ):** `pages/staff/StaffPage.tsx` dòng 281, 798, 868; `components/staff/StaffMissionAlertModal.tsx` 217, 254; `components/staff/StaffNavigationMap.tsx` 668; `components/staff/StaffStandbyView.tsx` 244; `components/staff/StaffClosureReportModal.tsx` 261; `components/staff/reports/StaffReportsView.tsx` 156.
   - **Citizen:** `components/citizen/SosModal.tsx` 1037; `components/citizen/CitizenReportsModal.tsx` 289, 410; `components/citizen/CitizenLiveTrackingMapModal.tsx` 499; `components/landing/HeroRadarMap.tsx` 653, 858.
   - **Admin:** `components/admin/audit/AuditTrailTable.tsx` 73; `components/admin/audit/AuditDetailDrawer.tsx` 66; `pages/admin/EscalationSettingsPage.tsx` 242; `components/admin/blocked/BlockedNumbersTable.tsx` 67.
   - **Ô lọc audit** `components/admin/audit/IncidentAuditTab.tsx` 72: cho nhập mã `SC-...`, gửi `incidentCode` thay vì `incidentId`. Vẫn nhận Guid nếu người dùng dán Guid.
2. **Lượt điều phối** (không có mã riêng):
   - `components/staff/reports/StaffReportsView.tsx` 155 ("Mã nhiệm vụ"): thay bằng `incidentCode` + biển số xe (`rescueUnit.plateNumber`), VD `SC-261117-0042 · 51B-003.14`.
   - `components/staff/StaffQrHandover.tsx` 204 ("Mã bàn giao"): hiển thị như trên. Nếu QR cần id để quét thì vẫn mã hóa Guid trong QR, chỉ đổi phần chữ hiển thị.
3. **Trạm:** `components/staff/team/StaffTeamView.tsx` 154 ("Mã trạm" = 8 ký tự Guid) → `teamData.stationCode` (kèm `stationName`). Màn này đọc `GET /api/users/my-team` (`StaffTeamResponseDto`), không phải `StationTeamDto`. Danh sách thành viên và Operator phụ trách trên màn này cũng có `staffCode`.
4. **Nhân sự:**
   - Web `pages/staff/StaffPage.tsx` 167, 185, 201 và `components/staff/profile/StaffProfileView.tsx` 108 (`ED-` + 4 ký tự Guid): dùng `staffCode`.
   - Mobile `screens/staff/StaffDashboardScreen.tsx` 221 (đang gán cứng `staffId="ST-8821"`): truyền `user.staffCode`.
5. **Audit / bản ghi kỹ thuật** (`AuditDetailDrawer.tsx` 76, `SystemAuditDetailDrawer.tsx` 84, 101: id bản ghi, `entityId`): giữ Guid vì chỉ Admin xem trong drawer chi tiết, nhưng nên:
   - rút gọn hiển thị (8 ký tự đầu + "…");
   - có nút copy Guid đầy đủ và tooltip `title={guid}`.

   Với audit sự cố, hiển thị `incidentCode` ở dòng chính.

- `components/staff/schedule/ShiftRequestsManager.tsx` (`#{req.id}`) hiện không được màn nào dùng, bỏ qua.
- Bản ghi cũ đã được migration cấp mã theo thứ tự thời gian tạo, nên không có sự cố hoặc nhân sự nào thiếu mã.

## 39. Cập nhật 18/11/2026: sửa sau đợt rà soát

**1. `GET /api/users/my-team` có thêm mã.** `stationCode`; `staffCode` trong `myTeamMembers[]`, `teamMembers[]`, `stationOperator`. `GET /api/users/station/{stationId}/staff` cũng có `staffCode`. Mục 38 đã sửa lại chỗ chỉ sai `StationTeamDto` cho màn "Tổ của tôi".

**2. Từ chối / thu hồi / đổi tiến độ không còn làm lệch trạng thái xe.** Lượt điều phối và trạng thái xe ghi chung một transaction. Hai người bấm cùng lúc thì một người thành công, người kia nhận **409** và dữ liệu không đổi. FE khi gặp 409 ở các nút này: tải lại nhiệm vụ (`GET /api/dispatch/assignments/{id}` hoặc `my-assignments`) rồi hiện trạng thái mới, không bấm lại tự động. Sự kiện realtime trạng thái xe giờ chỉ phát sau khi đã lưu, nên không còn sự kiện "ảo" khi lưu lỗi.

**3. Lịch sử báo cáo nghiệm thu của nhân viên** (`GET /api/dispatch/completion-reports`) có thêm báo cáo của **xe chưa gán tổ thuộc trạm mình**, khớp với `my-assignments`. FE không cần đổi gì.

**4. Sự cố đang leo thang mà tổ cuối từ chối / bị thu hồi.** Sự cố giữ trạng thái `Escalated` (vẫn trong hàng chờ, nhãn leo thang), không về `Verified`. Nhật ký sự cố có dòng "…Không còn tổ nào xử lý, sự cố vẫn đang leo thang — cần điều phối tổ thay thế ngay." Thông báo cho trung tâm là **ưu tiên cao**. Câu trả về giống trường hợp thường ("…sẽ giao xe thay thế" / "…đã trả về hàng chờ điều phối"). Hàng chờ Operator: sự cố `Escalated` không có lượt nào đang chạy cần nút "Giao xe" như sự cố `Verified`.

**5. Lọc audit theo một phần mã**, xem mục 38. Ô lọc ở `IncidentAuditTab.tsx` có thể cho gõ `0042` thay vì cả mã.

**6. Mã sự cố ở đầu nội dung thông báo**, dạng `[SC-261118-0003] …`, cho thông báo gửi người dân (xác minh, điều xe, xe đang tới, đã tới, hoàn tất) và thông báo cho trung tâm (tổ từ chối, sự cố tự đóng). FE không cần đổi gì; nếu muốn tô đậm thì tách phần `[...]` đầu chuỗi.

**7. Mobile/Web: người dùng đã đăng nhập trước khi deploy.** User lưu sẵn trong AsyncStorage / localStorage chưa có `staffCode`. Khi mở app, nếu user đã lưu thiếu `staffCode` (và role khác Citizen) thì gọi lại `GET /api/users/me` để cập nhật, không bắt đăng nhập lại.

## 40. Cập nhật 18/11/2026 (đợt 2): phạm vi trạm, hủy sự cố báo tổ, tổ đang bận, xe giải tỏa

**1. Operator chỉ thao tác nhiệm vụ của trạm mình.** Thu hồi (`PUT /api/dispatch/assignments/{id}/status` = Cancelled), từ chối thay, đổi tiến độ thay và nghiệm thu thay giờ trả **403** "Sự cố này thuộc trạm khác phụ trách." nếu Operator không thuộc trạm phụ trách sự cố và xe cũng không phải xe trạm mình (xe đi hỗ trợ). Admin không bị giới hạn. Operator vẫn được từ chối / nghiệm thu thay tổ như trước. FE: hiển thị `message` khi nhận 403, không cần đổi luồng.

**2. `GET /api/dispatch/assignments/{id}`: tổ nhận lượt luôn xem lại được lượt của mình**, kể cả quá 30 phút sau khi hoàn tất. Trước đây `StaffReportsView.tsx` (mở báo cáo nghiệm thu của nhiệm vụ cũ) bị 403. FE không cần đổi gì.

**3. Hủy sự cố khi tổ đang chạy** (`PUT /api/incidents/{id}/cancel`):
- Tổ nhận realtime `ReceiveAssignmentStatus` với `status = "Cancelled"` cho từng lượt bị thu hồi. `DispatchContext.tsx` đã upsert sự kiện này nên danh sách nhiệm vụ tự cập nhật.
- Tổ nhận push / thông báo ưu tiên cao: tiêu đề `LỆNH ĐIỀU PHỐI ĐÃ HỦY`, nội dung `[SC-…] Sự cố "…" đã bị hủy (lý do). Xe … dừng nhiệm vụ và quay về trạm.`, `data = { assignmentIds, cancelled: true }`.
- **FE web (staff):** khi nhiệm vụ đang mở (màn dẫn đường `StaffNavigationMap`, modal cảnh báo `StaffMissionAlertModal`) chuyển sang `Cancelled`, đóng màn đó và hiện thông báo "Lệnh đã bị hủy: {lý do}". Lý do nằm trong `notes` của lượt (`[THU HỒI XE]: …`).
- **Mobile:** khi nhận push có `data.cancelled = true`, nếu đang hiện `EmergencyAlertModal` hoặc nhiệm vụ đó thì đóng lại.
- Hủy đúng lúc tổ vừa nghiệm thu xong: trả **409** "Sự cố vừa chuyển sang trạng thái 'Completed', không thể hủy." FE tải lại sự cố.
- Người dân bấm hủy đúng lúc Operator vừa điều xe: trả **400** "Đội cứu hộ đang trên đường tới vị trí của bạn…" (như trước, giờ kiểm tra cả sau khi khóa).

**4. Tổ đang làm nhiệm vụ** (còn lượt chạy hoặc xe đang giải tỏa điểm nghẽn):
- `PUT /api/stations/{id}/teams/{teamId}` bỏ thành viên khi tổ đang chạy, hoặc rút một xe đang bận khỏi tổ → **409** "Tổ "X" đang làm nhiệm vụ (51B-…). Không rút xe, bớt thành viên hay xóa tổ…". Đổi tên, đổi vai trò, thêm người, thêm xe rảnh, rút xe đang rảnh vẫn được.
- Thêm vào tổ một xe đang làm nhiệm vụ của tổ khác → **409** "Xe … đang làm nhiệm vụ hoặc giải tỏa điểm nghẽn, không chuyển tổ được…".
- `DELETE /api/stations/{id}/teams/{teamId}` → **409** khi tổ đang bận.
- `PUT /api/users/{id}/assign-station-team` làm nhân viên rời tổ đang bận → **400** cùng thông điệp, không đổi gì.
- FE màn quản lý tổ (`stationTeamService.ts` và màn tổ của Operator/Admin): hiển thị `message` của 409/400, giữ nguyên form.
- Xóa tổ giờ là **xóa mềm**: tổ biến mất khỏi danh sách, xe về "chưa gán tổ", tên tổ dùng lại được. Lượt điều phối / báo cáo cũ vẫn giữ `stationTeamId` và (từ mục 41) vẫn trả `stationTeamName` kèm cờ `stationTeamDeleted: true`.

**5. Xe đang giải tỏa điểm nghẽn** (`/api/traffic/{id}/assign`): `PUT /api/rescue-units/{id}/status`, đổi trạm, xóa xe → **400** "Xe đang được giao giải tỏa điểm nghẽn giao thông. Hãy hủy giao hoặc đóng điểm nghẽn trước." Nút "Gỡ kẹt" trên màn xe nên ẩn khi xe đang giải tỏa (xem danh sách điểm nghẽn có `assignedRescueUnitId` = xe này).

**6. Yêu cầu hiện trường (chi viện…) tự hủy** khi sự cố đóng / bị hủy, hoặc khi lượt của tổ gửi yêu cầu kết thúc (từ chối, bị thu hồi, đã nghiệm thu). Realtime yêu cầu `Cancelled` được phát như khi tổ tự hủy; `responseNote` = "Tự hủy: …". `GET /api/field-requests` không còn trả yêu cầu của sự cố đã đóng. FE không cần đổi gì.

**7. Log leo thang** được đóng khi Operator xác minh sự cố đang leo thang và khi hủy sự cố đang leo thang. Nhật ký sự cố có dòng `DeEscalated` "Hạ thang: Operator đã xác minh sự cố…". Log cũ bị treo đã được migration `Close_Stale_Escalation_Logs` đóng. Màn leo thang của Admin sẽ thấy số "chưa xử lý" giảm. FE không cần đổi gì.

**8. Nhật ký gom / tách báo cáo trùng** ghi mã `SC-…` thay vì `#A1B2C3D4`. Nhật ký cũ giữ nguyên.

## 41. Cập nhật 19/11/2026: nhiệm vụ của tổ phân trang, tổ / xe đã xóa, chống gửi SOS trùng, chỉ đường qua backend, thông báo song ngữ

**1. `GET /api/dispatch/my-assignments` (web staff, `useStaffMission.ts` đang gọi 15 giây / lần).**
- Thêm `?scope=active` (chỉ lượt đang chạy, rất nhẹ), `?scope=history` (đã kết thúc), `?scope=all` hoặc bỏ trống (như cũ). Giá trị khác → **400**.
- Không truyền `scope` thì **chỉ trả 50 lượt mới nhất** (trước đây trả toàn bộ lịch sử).
- Danh sách giờ tính theo **tổ nhận lệnh lưu trên lượt**: xe chuyển sang tổ khác thì lượt cũ vẫn thuộc tổ cũ; có thêm lượt có báo cáo do chính mình nộp.
- **FE cần làm:** vòng polling 15 giây đổi sang `getMyAssignments('active')`; tab / danh sách "đã hoàn thành" gọi API lịch sử dưới đây.

**2. API mới `GET /api/dispatch/my-assignments/history?pageIndex=1&pageSize=20&from=&to=`** → `PaginatedResultDto<DispatchAssignmentResponseDto>` (`items`, `totalCount`, `pageIndex`, `pageSize`, `hasNextPage`). `pageSize` tối đa 100; `from`/`to` lọc theo thời điểm điều phối (UTC); `from > to` → 400. **FE cần làm:** màn lịch sử nhiệm vụ (web staff, mobile staff) dùng API này, có "Tải thêm".

**3. Tổ / xe đã xóa (giải thể) vẫn hiện tên.** `DispatchAssignmentResponseDto` có thêm `stationTeamDeleted` và `rescueUnitDeleted`; `completionReport.stationTeamDeleted`; lịch sử báo cáo nghiệm thu cũng có `stationTeamDeleted`. `stationTeamName` và biển số không còn null. **FE cần làm:** khi cờ = true, hiện "Tổ A (đã giải thể)" / "51B-… (đã xóa)", vì tên tổ có thể đã được tổ mới dùng lại. Nhân viên mở lại nhiệm vụ cũ của xe đã xóa giờ được 200 (trước 403).

**4. Chống gửi SOS trùng: `POST /api/incidents` nhận header `Idempotency-Key`** (hoặc trường `idempotencyKey` trong body), 8–64 ký tự chữ / số / `-` / `_`, khuyên dùng UUID v4.
- Gửi lại cùng khóa (mất mạng, timeout, bấm lại) → **200** trả lại đúng sự cố đã tạo, `data.idempotentReplay = true`, khách vẫn nhận `guestCancellationToken`. Không bị chặn "vừa gửi SOS, chờ 3 phút".
- Khóa đã dùng bởi người khác → **409**; khóa sai định dạng → **400**.
- **FE / mobile cần làm:** sinh UUID **một lần cho mỗi lần bấm gửi SOS**, giữ nguyên khi tự gửi lại (retry, hàng đợi offline), chỉ tạo khóa mới khi người dùng gửi SOS mới. Lưu ý giới hạn 5 SOS / phút / IP vẫn tính cả lần gửi lại.

**5. Chỉ đường cho tổ qua backend: `GET /api/dispatch/assignments/{id}/route?fromLat=&fromLng=`** (RescueStaff của tổ, Operator / Admin có quyền xem sự cố; khác → 403).
- Trả `points` (polyline lat/lng), `steps[]` (`type`, `modifier`, `roadName`, `distanceMeters`, `durationSeconds`, `latitude`, `longitude` — đúng các trường OSRM mà `routingService.ts` đang dùng), `distanceKm`, `durationMinutes`, `isApproximate`.
- `fromLat`/`fromLng` tùy chọn (GPS thiết bị mới nhất); không gửi thì backend dùng vị trí xe, xe chưa có GPS thì vị trí trạm. Gửi một trong hai → 400.
- Máy chủ chỉ đường lỗi → `isApproximate = true`, `points` là đoạn thẳng, `steps` rỗng (FE vẽ nét đứt như hiện tại).
- **FE cần làm:** `routingService.calculateDrivingRoute` (đang gọi thẳng `router.project-osrm.org` từ trình duyệt) đổi sang gọi API này rồi dựng `TurnByTurnStep` từ `steps` bằng `mapManeuver` / `buildInstruction` sẵn có. Backend dùng OSRM tự host (bản đồ Việt Nam), không phụ thuộc máy chủ demo công cộng. Mobile làm chỉ đường sau này dùng cùng API.

**6. Thông báo song ngữ.** Thông báo mới lưu cả tiếng Việt và tiếng Anh.
- `GET /api/notifications` trả theo `Accept-Language` / `?culture=` của request (thông báo cũ chỉ có tiếng Việt).
- Realtime `ReceiveNotification` và push FCM gửi theo **ngôn ngữ giao diện của người nhận**, backend ghi lại khi đăng nhập và khi `PUT /api/users/fcm-token` (theo `Accept-Language` của request).
- API mới `PUT /api/users/ui-language` body `{ "language": "vi" | "en" }` (khác → 400).
- **FE / mobile cần làm:** gửi `Accept-Language` đúng ngôn ngữ đang chọn ở mọi request (nhất là đăng nhập, đăng ký FCM token); khi người dùng đổi ngôn ngữ trong app thì gọi `PUT /api/users/ui-language`; khi đổi ngôn ngữ, tải lại danh sách thông báo.

**7. Push FCM.** Backend tự xóa FCM token khi Firebase báo token đã chết (gỡ app, khác project). **Mobile cần làm** (chưa có): lấy *FCM device token* (không phải Expo push token, cần development build), gọi `PUT /api/users/fcm-token` sau khi đăng nhập và mỗi khi token đổi (`onTokenRefresh`); tạo kênh Android `EMERGENCY_DISPATCH` với âm `emergency_alarm`. Mỗi tài khoản giữ một token (thiết bị đăng ký sau cùng nhận push).

## 42. Cập nhật 22/11/2026: AI tự điều phối bằng "3 AI bỏ phiếu"

Backend thêm chế độ mới cho AI tự điều phối: **TriageVL-3B + ResNet-50 + YOLO11n-cls** cùng nhận diện. Hệ thống chỉ tự điều xe khi **TriageVL đạt ngưỡng** và **ít nhất một trong hai model CNN cùng loại sự cố, cũng đạt ngưỡng**. Mức điều phối lấy **mức cao nhất** trong nhóm đa số; nếu cao hơn mức của TriageVL thì sự cố được nâng mức trước khi chọn tổ. Bỏ qua (nghi trùng / hết xe) thì giữ nguyên mức cũ.

**1. Cài đặt điều phối (Admin): `GET/PUT /api/settings/dispatch` có thêm `autoDispatchMode`** = `"Ensemble"` (mặc định, 3 AI bỏ phiếu) hoặc `"Single"` (cách cũ: chỉ TriageVL). Giá trị khác → 400. **FE cần làm:** thêm lựa chọn "Cách AI quyết định: 3 AI bỏ phiếu / Chỉ TriageVL" cạnh ô ngưỡng độ tin cậy; (cập nhật tối 22/11: 2 model CNN chạy ngay trong backend, không cần YoloService, nên không cần gợi ý gì thêm.)

**2. Phiếu của từng model.** `aiClassification.ensembleVotes` trong sự cố (null khi chưa bỏ phiếu) và `votes` trong sự kiện realtime `ReceiveAutoDispatched`: mảng 3 phần tử `{ model, incidentType ("fire" | "accident" | "none"), severity (0–3), confidence, confidenceSource ("logprob" | "softmax"), isAvailable, inMajority, error }`. Phần tử đầu luôn là TriageVL-3B. **FE cần làm:** trong khung AI của chi tiết sự cố (web Operator / Admin), hiện bảng nhỏ 3 dòng: model, kết quả (VD "Cháy · L3"), độ tin cậy %, dấu ✓ khi `inMajority`, "không khả dụng" khi `isAvailable = false`. Toast "AI đã tự điều phối" có thể hiện tóm tắt "3/3 đồng ý" hoặc "2/3 đồng ý".

**3. Mã lý do mới trong `autoDispatchReasonCode`** (đã có ghi chú song ngữ trong `autoDispatchNote`): `ensemble-no-majority` (không CNN nào đồng ý với TriageVL ở ngưỡng), `ensemble-unavailable` (2 model CNN không chạy được, ví dụ không tải hoặc không đọc được ảnh), `ensemble-no-photo` (sự cố không có ảnh). **FE cần làm:** nếu FE đang dịch theo mã thì thêm 3 mã này; nếu hiển thị `autoDispatchNote` thì không cần đổi.

Mobile không cần làm gì (chỉ web Operator / Admin dùng phần này).

## 43. Cập nhật 23/11/2026: gợi ý địa chỉ khi người dân nhập địa chỉ chưa cụ thể

Backend **không thay đổi gì**. Gợi ý địa chỉ do FE / mobile gọi thẳng Mapbox như hiện nay. Backend chỉ nhận `latitude`, `longitude`, `locationAddress` khi tạo sự cố; việc điều xe dựa vào toạ độ, chuỗi địa chỉ chỉ để hiển thị.

**Hiện trạng:**
- Web, form SOS (`components/citizen/SosModal.tsx`): đã có gợi ý khi gõ, không cần làm thêm, trừ lỗi ở mục 2.
- Mobile, form SOS (`SosConfirmModal`, `MediaReportModal`): chỉ hiện địa chỉ GPS, chưa cho nhập nên chưa có gợi ý.
- Mobile, `SafetyMapScreen`: có ô tìm kiếm kèm gợi ý, nhưng chỉ để xem bản đồ.

**1. Mobile: thêm ô nhập địa chỉ có gợi ý vào form SOS.** Dùng khi GPS không lấy được, GPS sai, hoặc người dân báo sự cố ở chỗ khác chỗ mình đang đứng.

**FE cần làm:**
- **Ô nhập địa chỉ.** Trong `components/citizen/SosConfirmModal.tsx`, cạnh "Address Pill", thêm nút "Sửa vị trí" để mở ô nhập. Làm tương tự cho `MediaReportModal.tsx`. Giá trị ban đầu của ô là địa chỉ GPS hiện tại.
- **Danh sách gợi ý.**
  - Gõ từ 3 ký tự trở lên, chờ khoảng 400 ms rồi gọi `mapboxService.searchLocation`. Chép cách chờ này từ `SafetyMapScreen.handleSearchChange`.
  - Hiện tối đa 5 gợi ý ngay dưới ô. Đang tìm thì hiện vòng xoay; không có kết quả thì hiện "Không tìm thấy, hãy thử ghi rõ hơn (số nhà, tên đường, phường)".
  - Huỷ lần tìm cũ khi người dân gõ tiếp, để gợi ý cũ không đè lên gợi ý mới.
- **Ưu tiên kết quả gần.** Thêm tham số tuỳ chọn `proximity` cho `searchLocation` (truyền toạ độ GPS hiện tại, nếu có) và nối vào URL Mapbox `&proximity=<lng>,<lat>`. Không có tham số này, gõ "Lê Văn Việt" có thể ra kết quả ở tỉnh khác.
- **Khi chọn gợi ý.** Giữ toạ độ đã chọn: `{ latitude, longitude, address: item.name, source: 'manual' }`. Đổi `onConfirm` để truyền cả vị trí này về `HomeScreen`.
- **Khi gửi SOS.** Trong `HomeScreen.handleConfirmSosDispatch` và luồng gửi kèm ảnh tương ứng, hiện cả hai đều gọi lại `refreshLocation` rồi lấy toạ độ GPS. Nếu có vị trí `manual` thì phải dùng vị trí này cho `checkOutsideServiceArea` và `createIncident` (`latitude`, `longitude`, `locationAddress`), không lấy GPS đè lên. Đây cũng là lỗi đã gặp ở web, xem mục 34: SosModal ghi đè toạ độ ghim.
- **Nếu người dân gõ mà không chọn gợi ý:** không gửi luôn. Hiện "Chọn một địa chỉ trong danh sách" hoặc tự lấy gợi ý đầu tiên, nhưng phải cho người dân xem lại trước khi gửi. Một chuỗi địa chỉ không có toạ độ thì không điều xe được.
- **Khi GPS lỗi.** Hiện `HomeScreen` vẫn mở modal xác nhận, nhưng lúc gửi lại gọi GPS nên lỗi. Hãy mở sẵn ô nhập địa chỉ và ghi "Không lấy được vị trí, hãy nhập địa chỉ".

**2. Web + mobile: không dùng Nominatim cho gợi ý khi đang gõ.** Quy định sử dụng của Nominatim (OpenStreetMap) cấm làm gợi ý-khi-gõ phía client; dùng nhiều sẽ bị chặn IP. Hiện các hàm sau tự chuyển sang Nominatim cho từng lần gõ khi Mapbox lỗi hoặc không có kết quả:
- Web: `searchAddress` và `searchAddressInArea` trong `services/admin/geocodeService.ts`. Các hàm này đang được dùng ở `SosModal.tsx`, `AddressSearchField.tsx` (trạm, tài khoản, nhân viên) và `operator/livemap/CreateIncidentPanel.tsx`.
- Mobile: `mapboxService.searchLocation` trong `services/mapbox.service.ts`, đang được `SafetyMapScreen` gọi mỗi lần gõ.

**FE cần làm:**
- Thêm tuỳ chọn `{ fallbackToNominatim?: boolean }`, mặc định `false`, cho các hàm trên. Khi đang gõ thì chỉ dùng Mapbox.
- Chỉ bật Nominatim khi người dân **chủ động bấm** nút tìm hoặc lúc gửi. Mỗi lần bấm gọi Nominatim đúng một lần. `forwardGeocode` và `reverseGeocode` trong `services/mapboxService.ts` của web đang làm đúng kiểu này.
- Mobile: Nominatim yêu cầu `User-Agent` nhận diện được ứng dụng, giữ header hiện tại.

**Kiểm tra:**
- Mobile: tắt GPS → mở SOS → nhập "Lê Văn Việt Thủ Đức" → hiện gợi ý ở TP.HCM → chọn → gửi. Sự cố trên web Operator ở đúng toạ độ đã chọn, không phải vị trí GPS.
- Chọn một địa chỉ ngoài vùng phục vụ → hiện `OutOfServiceAreaModal`.
- Mạng chậm, gõ nhanh: gợi ý không nhảy lung tung.
- Web và mobile: chặn Mapbox (sai token) → gõ địa chỉ → không có request nào tới `nominatim.openstreetmap.org` cho tới khi bấm nút tìm.

## 44. Cập nhật 23/11/2026: sửa lỗi "unparseable" (ca SC-261123-0390)

**Nguyên nhân** (đã xem `rawResponse` trong DB; không phải do hết token): TriageVL trả **2 object JSON liền nhau**. Object thứ nhất có loại, mức độ và `description`; object thứ hai chỉ để chứa `description_en`, vì adapter chưa được dạy trả trường này. `extract_json` bản cũ không đọc được kiểu này nên đổi kết quả thành none/0 kèm `#unparseable`, trong khi vẫn gửi độ tin cậy 0,99.

**Đã sửa:**
- **Backend:** khi AI service trả `unparseable`, backend tự đọc lại `raw_response`. Object đầu quyết định loại và mức độ, object sau chỉ bổ sung trường còn thiếu. Nếu JSON bị cắt giữa chừng, backend vẫn lấy được loại và mức độ khi 2 trường này đã có. Nếu không đọc được gì thì `confidenceScore = 0` và `confidenceSource = "unparseable"`, không còn "AI 99%".
- **`ai_service.py`:** sửa cùng cách ngay tại nguồn, và tăng `AI_MAX_NEW_TOKENS` mặc định từ 320 lên 512. Cần upload bản mới lên dataset Kaggle.

**FE cần làm (tùy chọn):** khi `aiClassification.confidenceSource = "unparseable"`, hiện "—" thay cho phần trăm độ tin cậy. Ngoài ra không cần đổi gì: tóm tắt AI giờ là câu mô tả, không còn đoạn JSON thô.

Ca SC-261123-0390 đã lưu trong DB không tự sửa lại; Operator chốt tay như bình thường.

## 45. Cập nhật 23/11/2026: người dân chỉ thấy xe khi tổ đã nhận lệnh

**Lỗi:** staff chưa bấm nhận lệnh mà màn hình người dân đã hiện biển số, vị trí, lộ trình và ETA của xe. Lúc đó tổ vẫn có thể từ chối và trung tâm đổi xe khác, nên người dân thấy sai xe.

**Backend đã sửa** (chỉ áp dụng khi người gọi là Citizen; Operator, Admin và staff vẫn thấy như cũ):
- `GET /api/dispatch/tracking/incident/{id}`: bỏ các lượt còn `Dispatched`. Khi mọi xe đều chưa được nhận lệnh, API trả `units = []`, `dispatchStatus = "PendingDispatch"`, `plateNumber = null`, message "Đã giao sự cố cho đội cứu hộ, đang chờ đội xác nhận nhận lệnh." Xe hiện ra từ `Accepted` trở đi.
- `GET /api/dispatch/assignments/incident/{id}`: với Citizen chỉ trả lượt `Accepted`, `EnRoute`, `OnScene` hoặc `Completed`.
- `GET /api/incidents/my-reports`: `dispatchedUnits` cũng chỉ còn 4 trạng thái trên (bỏ xe chờ nhận lệnh, đã từ chối và bị hủy).
- SOS được gộp vào sự cố đang xử lý: `linkedTo.assignedUnitPlates` bỏ xe chờ nhận lệnh, nên FE sẽ hiện "Đang điều phối xe".
- Thông báo cho người dân:
  - Lúc điều xe: "Đã giao sự cố cho đội cứu hộ", không còn biển số.
  - Lúc tổ nhận lệnh: thông báo mới "Đội cứu hộ đã nhận lệnh — Xe {biển số} đã nhận lệnh và đang chuẩn bị xuất phát…".
  - Lúc xe xuất phát và tới nơi: như cũ.

**FE/mobile:** không bắt buộc đổi gì, vì `PendingDispatch` và `units` rỗng đã được xử lý sẵn.
- Nên đổi câu "Chưa có thông tin xe cứu hộ đang di chuyển." ở web (`CitizenLiveTrackingMapModal.tsx`) và mobile (`CitizenTrackingModal`) thành message API trả về, hoặc thành "Đang chờ đội cứu hộ nhận lệnh". Khi đó người dân biết sự cố đã được giao.
- Màn hình theo dõi nên tải lại tracking khi nhận thông báo "Đội cứu hộ đã nhận lệnh", vì đó là lúc xe bắt đầu hiện.

## 46. Cập nhật 23/11/2026: độ tin cậy AI lúc nào cũng 95%

**Nguyên nhân:** từ 13:31 ngày 23/11, notebook Kaggle chạy `ai_service.py` bản rất cũ. Bản này không tính xác suất token, chỉ trả cố định 0.95 khi là sự cố và 0.85 khi không phải. Backend lưu kèm `aiClassification.confidenceSource = "heuristic"`. Đây không phải lỗi FE.

**Đã sửa:**
- `ai_service.py` có `SERVICE_VERSION`, và `/health` trả về `service_version`.
- Notebook Kaggle tự dừng nếu dataset chỉ có bản cũ.
- Backend ghi cảnh báo vào log khi gặp bản cũ.

**FE cần làm (nên làm):** khi `confidenceSource` khác `"logprob"`, không hiện số phần trăm như một xác suất thật.
- `"heuristic"`: hiện "Ước lượng", hoặc "—" kèm tooltip "AI service bản cũ, chưa có độ tin cậy thật".
- `"unparseable"`: hiện "—" (như mục 44).

## 47. Cập nhật 23/11/2026: staff tổ khác thấy popup nhận lệnh của tổ được giao (lỗi web FE)

**Hiện tượng:** giao sự cố cho tổ 1 (staff1, staff2), nhưng màn hình của staff tổ 2 lại bật popup "LỆNH ĐIỀU ĐỘNG" kèm nút xác nhận.

**Backend đã đúng, đã kiểm tra trên DB thật ngày 23/11:**
- Push "LỆNH ĐIỀU PHỐI" của các ca giao cho tổ 1 (0391, 0397, 0400, 0403, 0404, 0411, 0412) chỉ gửi cho staff1 và staff2. Ca của tổ 2 chỉ gửi cho staff3 và staff4.
- `GET /dispatch/my-assignments` lọc theo tổ.
- SignalR `ReceiveJobAssigned` chỉ gửi tới `Clients.Users(id thành viên tổ)`.
- API nhận lệnh, cập nhật và nghiệm thu đều trả 403 nếu không cùng tổ. Lịch sử trạng thái chưa có lần nào bị tổ khác thao tác.

**Nguyên nhân: kết nối SignalR của web không đổi theo tài khoản.**
- `AuthContext.logout()` chỉ `navigate` rồi xóa token. Nó không gọi `incidentHubService.stop()` và không tải lại trang.
- `useStaffMission` gọi `incidentHubService.start()` nhưng hàm dọn dẹp của effect không `stop()`.
- `incidentHubService.start()` thấy kết nối chưa `Disconnected` thì dùng lại kết nối cũ.
- SignalR gắn danh tính người dùng **lúc kết nối**. Đăng xuất staff1 rồi đăng nhập staff3 trên cùng tab thì kết nối vẫn mang danh tính staff1. Vì vậy staff3 nhận `ReceiveJobAssigned` của tổ 1 và popup bật lên.
- Bấm "Nhận lệnh" lúc đó thì backend trả 403, web hiện "LỖI PHÂN QUYỀN TỔ". Nhưng popup và còi hú đã xuất hiện sai người.
- Mở nhiều tab cùng trình duyệt với các tài khoản khác nhau cũng gây lỗi tương tự, vì `localStorage` dùng chung: tab cũ gọi REST bằng token mới nhưng hub vẫn là tài khoản cũ.

**Web FE cần sửa:**
1. `incidentHubService`: thêm hàm ngắt ngay, không trễ. Ví dụ `reset()` gọi `connection.stop()` ngay, đặt `connection = null`, `startPromise = null`, `registeredEvents.clear()` và giữ nguyên danh sách listener.
2. `AuthContext.logout()` và `login()` (trước khi lưu token mới): `await incidentHubService.reset()`.
3. `incidentHubService.start()`: lưu `sub` hoặc `userId` của token đã dùng để kết nối. Nếu token hiện tại thuộc người khác thì `reset()` rồi kết nối lại.
4. Phòng thủ trong `useStaffMission.onJobAssigned` và `onAssignmentStatus`: bỏ qua sự kiện có `assignmentDto.stationTeamId` khác tổ của mình (lấy từ `/users/me/team` hoặc store), trừ khi `stationTeamId` là null (xe chưa gán tổ).
5. Nhiều tab: lắng nghe sự kiện `window` `storage`. Khi `API_CONFIG.TOKEN_KEY` đổi sang người khác thì `reset()` hub và tải lại dữ liệu, hoặc `location.reload()`.

**Mobile (lỗi nhỏ, cùng nhóm):** `StaffDashboardScreen.handleAcceptEmergency` gặp lỗi khi `updateStatus(..., 'Accepted')` (VD 403 tổ khác) thì chỉ `console.warn` mà vẫn `navigate('IncidentOverview')`, trông như nhận lệnh thành công. Cần hiện `Alert` với message của backend, không chuyển màn hình, rồi gọi `getMyAssignments(true)`.

**Cách test:**
- Đăng nhập staff1, đăng xuất, rồi đăng nhập staff3 trên **cùng tab**. Giao sự cố cho tổ 1: màn hình staff3 không được bật popup.
- Lặp lại với 2 tab cùng trình duyệt.
- Muốn test 2 tài khoản song song khi chưa sửa thì dùng 2 trình duyệt, hoặc 1 cửa sổ thường và 1 cửa sổ ẩn danh.

## 48. Cập nhật 23/11/2026: người báo trùng được theo dõi sự cố gốc

**Quy tắc mới (backend):** khi Operator **xác nhận trùng** một báo cáo (`PUT /api/incidents/{id}/confirm-duplicate`, báo cáo chuyển sang `Cancelled` + `cancellationReason = Duplicate`), người dân có tài khoản đã gửi báo cáo đó được xem và theo dõi **sự cố gốc** như người báo gốc. Báo cáo còn ở trạng thái `Linked` (chưa xác nhận) thì chưa được.

**Những gì người báo trùng dùng được với id sự cố gốc (`linkedToIncidentId`):**
- `GET /api/incidents/{parentId}`: trả `viewedAsDuplicateReporter = true` và đã ẩn các trường `reportedByUserId`, `reporterName`, `reporterPhone`, `reporterMedicalProfile`, `mediaItems` (ảnh/video của người báo gốc), `operatorNotes`, thông tin khóa/người hủy và `aiClassification.rawResponse`. Vẫn có mã, tiêu đề, mô tả, địa chỉ, tọa độ, trạng thái, mức độ và tóm tắt AI.
- `GET /api/dispatch/tracking/incident/{parentId}`: theo dõi xe, lộ trình và ETA. Vẫn chỉ hiện xe tổ đã nhận lệnh (mục 45).
- `GET /api/dispatch/assignments/incident/{parentId}`.
- SignalR `SubscribeIncident(parentId)`: nhận `ReceiveIncidentStatus` và `ReceiveAssignmentStatus` như người báo gốc.
- **Không** dùng được: hủy sự cố, gửi bổ sung, xem danh sách bổ sung (`GET .../supplements` có tên những người báo khác).

**Thông báo:**
- Lúc Operator xác nhận trùng, người báo nhận: "Báo cáo của bạn trùng với sự cố đang xử lý". Thông báo có `incidentId = parentId`, `data = { reportId, parentIncidentId }`.
- Cập nhật 25/11/2026: thông báo tiến độ (đã giao đội, tổ nhận lệnh, xe đang đến, xe tới nơi, hoàn tất) chỉ gửi cho người báo gốc. Người báo trùng không nhận các dòng thông báo này trong danh sách chuông/push; vẫn nhận cập nhật theo dõi qua SignalR `ReceiveIncidentStatus` / `ReceiveAssignmentStatus` và API. Client cập nhật bản đồ/trạng thái từ các event này, không tự tạo chuông thông báo tiến độ cho người báo trùng. Thông báo xác nhận trùng ở trên và cảnh báo khu vực Citizen là các luồng riêng, giữ nguyên.

**FE/mobile cần làm:**
1. **"Báo cáo của tôi"** (`GET /incidents/my-reports`): với báo cáo `status = Cancelled` và `cancellationReason = Duplicate` có `linkedToIncidentId`, hiện nhãn "Trùng với sự cố đang xử lý" kèm nút **"Theo dõi sự cố gốc"**. Nút mở màn chi tiết hoặc màn theo dõi xe với `linkedToIncidentId`.
2. **Bấm thông báo** có `data.parentIncidentId` (hoặc `incidentId` là sự cố gốc) → mở màn theo dõi sự cố gốc.
3. **Màn chi tiết** khi `viewedAsDuplicateReporter = true`:
   - Ẩn các nút hủy sự cố và bổ sung thông tin.
   - Không gọi API danh sách bổ sung.
   - Không hiện khối người báo và hồ sơ y tế.
   - Thêm dòng "Bạn đang theo dõi sự cố này vì báo cáo của bạn đã được xác nhận trùng".

## 49. Thông báo khu vực có sự cố cho Citizen — 23/11/2026

Backend bổ sung thông báo cho **tất cả tài khoản Citizen Active chưa xóa**, kể cả offline. Không cần GPS người nhận. Điều kiện duy nhất theo hai nhánh: **Operator/Admin xác minh có sự cố**, hoặc **AI giao nhiệm vụ thành công và RescueStaff nhận nhiệm vụ**. AI tự tin cao nhưng chưa giao/nhận chưa phát. Mỗi sự cố gốc thông báo một lần.

Nội dung chỉ có “Có sự cố tại [khu vực báo cáo]” / “An incident has been reported at [reported area]”. Không hiển thị người báo, ảnh hay hồ sơ y tế. Không bổ sung thông báo đóng/hủy cho toàn bộ Citizen trong chức năng này.

**Client cần tích hợp (backend không sửa FE/mobile):**

- Thêm enum `NotificationType.CitizenIncidentAlert = 6` (giữ nguyên các giá trị cũ).
- Tiếp tục nhận `ReceiveNotification` của SignalR và FCM. Hộp thư vẫn qua `GET /api/notifications`.
- Hộp thư/realtime: đọc `dataJson.type = "citizen_incident_alert"`, `publicAlertId`. Push FCM: `data.type = "CitizenIncidentAlert"`, `notificationId`, `publicAlertId`. Hai lớp payload theo quy ước sẵn có, không coi là JSON cùng kiểu.
- Khi mở thông báo, gọi `GET /api/citizen-incident-alerts/{publicAlertId}` bằng Citizen JWT. DTO gồm đúng `id`, `area`, `message`, `createdAt`. Không điều hướng tới `/api/incidents/{id}`: `incidentId` trong notification mới luôn `null`.
- Nếu cần danh sách riêng: `GET /api/citizen-incident-alerts?pageIndex=1&pageSize=20`. Chỉ đọc được thông báo của người gọi, ID người khác trả 404.
- Khử trùng popup theo `notificationId` khi FCM và SignalR cùng đến hoặc nhà cung cấp gửi lại. Hiển thị mức thông tin thường, không dùng chuông/DND bypass của RescueStaff.
- Dùng `Accept-Language: vi/en` khi đọc API; cập nhật `UiLanguage` và FCM token bằng API có sẵn để push đúng ngôn ngữ.

Backend mặc định bật từ migration `20261125090000_EnableCitizenIncidentAlertsByDefault`, kèm mốc UTC được lưu trong DB. Migration bật cấu hình cũ đang tắt một lần, không phát bù các xác nhận trước mốc. Sau đó Admin vẫn tắt/bật qua `PUT /api/settings/citizen-incident-alerts`; restart không thay đổi lựa chọn hay mốc đã lưu. Tắt dừng tạo/gửi mới; thông báo đã lưu không bị xóa.

Backend xử lý lưu bền, chống tạo hai lần, retry FCM và kiểm tra người nhận còn Active trước khi gửi. Hiển thị push trên thiết bị vẫn cần token, quyền thông báo và cấu hình Firebase hợp lệ; chưa thể coi kiểm thử unit/PostgreSQL là kiểm thử hiển thị trên điện thoại.

Chi tiết API: [API_DOCUMENTATION.md](API_DOCUMENTATION.md); kịch bản: [CITIZEN_INCIDENT_ALERTS_TESTING.md](CITIZEN_INCIDENT_ALERTS_TESTING.md).

## 50. Bản đồ sự cố công khai cho Citizen — 24/11/2026

**BE đã bổ sung API + SignalR; chưa sửa Web/Mobile.** Chỉ hiện sự cố đang hoạt động đã được Operator/Admin xác minh, hoặc AI đã giao và RescueStaff đã nhận. Không hiện chỉ vì AI tự tin cao. Mọi Citizen Active có thể xem, độc lập công tắc gửi thông báo và danh sách người nhận thông báo trước đó.

**Client tích hợp:**

1. Dùng Citizen JWT gọi `GET /api/citizen-map/incidents`. Có thể truyền đủ `south,west,north,east` theo vùng bản đồ và `pageIndex,pageSize` (mặc định 100, tối đa 500). Đọc đủ phân trang nếu muốn hiện toàn bộ kết quả; DTO nằm trong `response.data.items`.
2. Vẽ marker từ `latitude`, `longitude`; dùng `id` làm khóa. Popup chỉ dùng `area`, `message`, `eventType`, `severity`, `status`, thời gian nếu cần. Không gọi `/api/incidents/{id}` để lấy thông tin bổ sung của người khác.
3. Hub `/hubs/incidents`: đăng ký listener `ReceiveCitizenMapChanged`, kết nối, gọi `SubscribeCitizenMap()`, rồi tải snapshot hiện tại. Sau reconnect phải subscribe và tải lại. Khi thoát bản đồ gọi `UnsubscribeCitizenMap()` và dọn listener.
4. Sự kiện chỉ có `{ revision, changedAt }`. Nhận sự kiện thì gọi lại API theo vùng đang xem, thay thế snapshot hoặc đối chiếu ID để gỡ marker không còn trả về. Không xử lý như `ReceiveIncidentUpdate` của Operator; không append marker mãi mà bỏ qua xóa.
5. Worker quét khoảng 10 giây; mạng có thể làm mất sự kiện. Luôn tải lại khi mở/reconnect và nên có polling dự phòng. Không dùng `revision` như số tăng dần; chỉ khử trùng bằng so sánh bằng nhau.
6. Nếu mở bản đồ từ thông báo Citizen, lấy `publicAlertId` rồi gọi `GET /api/citizen-map/incidents/by-alert/{publicAlertId}` để lấy marker và căn giữa. Nếu 404 thì sự cố không còn công khai/đang hoạt động: vẫn có thể xem nội dung thông báo lịch sử bằng API thông báo, nhưng không vẽ marker cũ.
7. `Accept-Language: vi/en` chọn ngôn ngữ message/nhãn khu vực. Khi đổi ngôn ngữ, tải lại API. Tọa độ không đổi; các mã enum giữ nguyên.

Danh sách/chi tiết đều kiểm tra tài khoản còn Active. Sự cố hoàn tất, hủy, xóa hoặc gộp trùng sẽ biến mất khỏi API; lần quét tiếp theo phát tín hiệu cập nhật. Sự kiện chỉ chứa revision/thời gian, không phát ảnh, thông tin người báo, dữ liệu y tế hay vị trí xe cho toàn bộ người dân.

Phần bản đồ không phát thêm notification, FCM, SMS và không thay công tắc phát thông báo. Không cần migration mới; cấu trúc và dữ liệu DB hiện có được giữ nguyên. Contract đầy đủ trong [API_DOCUMENTATION.md](API_DOCUMENTATION.md).

## 51. Cập nhật 25/11/2026: realtime còn thiếu ở mobile và cảnh báo mất GPS (theo nhận xét tài liệu)

Bối cảnh: tài liệu báo cáo ghi NFR realtime qua SignalR (< 1 s), nhưng hiện tại chỉ web dùng SignalR. Backend **không cần đổi gì**: hub `/hubs/incidents`, `/hubs/tracking` và các sự kiện đã có đủ (xem mục 3.3 và `API_DOCUMENTATION.md`).

**1. [Mobile] Nối SignalR** (mục 3.3 cũ: web đã làm, mobile chưa).
- Cài `@microsoft/signalr`, kết nối với `accessTokenFactory` (token qua query `access_token`), bật `withAutomaticReconnect`.
- Citizen: `SubscribeIncident(incidentId)` trên `/hubs/tracking` khi mở màn theo dõi; nghe `ReceiveRescueUnitLocation`, `ReceiveAssignmentStatus`, `ReceiveIncidentStatus`. Giữ polling hiện tại (5 s ở `CitizenTrackingModal`, 2,5 s ở `SafetyMapScreen`) chỉ làm dự phòng khi mất kết nối, giãn ra 30–60 s.
- Staff: nghe `ReceiveJobAssigned`, `ReceiveAssignmentStatus`, `ReceiveTrafficTaskAssigned`, `ReceiveNotification`, `ForceLogout` trên `/hubs/incidents`.

**2. [Mobile] Gửi GPS dày hơn khi có nhiệm vụ.** `IncidentOverviewScreen` đang gửi mỗi **15 s**; tài liệu (BR-23) yêu cầu dày hơn. Đề xuất 4–5 s khi lượt đang `Accepted / EnRoute`, giữ 15 s khi `OnScene`. Dùng `PUT /api/rescue-units/{id}/location` như hiện tại, hoặc hub `UpdateLocation` trên `/hubs/tracking` (cần token RescueStaff đúng trạm của xe).

**3. [Web] Cảnh báo "Signal Lost" trên live map.** Xe đang có nhiệm vụ mà `lastLocationUpdateAt` (hoặc thời điểm sự kiện `ReceiveRescueUnitLocation` cuối) cũ hơn **60 s** → marker nhấp nháy và nhãn "Mất tín hiệu GPS". Không cần API mới: dữ liệu đã có trong `DispatchContext`.

Khi làm xong 1–3, báo nhóm tài liệu sửa lại các mục 8.2, 8.3, 8.5, 8.7 trong `D:\SEP490\CAP_NHAT_TAI_LIEU_GDOC.md`.

## 52. Cập nhật 25/11/2026: tổ không phản hồi lệnh → hệ thống tự rút lệnh

**Backend (áp dụng cho mọi lệnh, AI tự điều lẫn Operator điều tay):** worker quét mỗi 30 giây. Lượt điều phối còn `Dispatched` quá `escalation.acceptTimeoutMinutes` phút (mặc định **3**, `0` = tắt, từ 1 đến 30, bước 0.5) thì hệ thống:
- Chuyển lượt sang `Rejected` với `rejectionReason = "NoResponse"`, ghi chú "Hệ thống tự rút lệnh: tổ không phản hồi sau X phút."
- Trả xe về `Available` và tự hủy yêu cầu hiện trường của lượt đó.
- Đưa sự cố về hàng chờ `Verified`. Sự cố đang leo thang thì giữ `Escalated`; nếu tổ khác đã nghiệm thu thì sự cố tự đóng.
- Ghi log:
  - lịch sử trạng thái lượt (`changedByUserId = null`);
  - audit sự cố: `action = AssignmentRejected`, `actorRole = "System"`, `newStateJson.autoWithdrawn = true`, kèm biển số, tổ và giờ phát lệnh;
  - log server.
- Gửi thông báo:
  - **Operator trạm phụ trách + Operator trạm có xe + Admin:** "TỔ KHÔNG PHẢN HỒI LỆNH ĐIỀU PHỐI — [mã] Tổ X (N thành viên) với K xe (biển số) không nhận lệnh sau 3 phút. Hệ thống đã rút lệnh và trả xe. Sự cố đã về hàng chờ, cần điều xe thay thế." Ưu tiên cao. `data` có `teamId`, `teamName`, `memberCount`, `unitCount`, `plates`, `assignmentIds`, `reason = "NoResponse"`.
  - **Thành viên tổ:** "LỆNH ĐIỀU PHỐI ĐÃ BỊ RÚT", kèm SignalR `ReceiveAssignmentStatus` với `status = Rejected`.

**FE web/mobile cần làm:**
1. **Admin → Cấu hình leo thang:** thêm ô "Thời gian chờ tổ nhận lệnh (phút)" cho `acceptTimeoutMinutes` (0 = tắt). Nếu PUT không gửi trường này thì backend dùng mặc định 3.
2. **Staff (web `useStaffMission.onAssignmentStatus`):** khi `status = "Rejected"` và `rejectionReason = "NoResponse"` thì đóng popup nhận lệnh, tắt còi, hiện toast "Lệnh đã bị rút do tổ không phản hồi". Hiện code chỉ xử lý Accepted / EnRoute / OnScene / Completed. Mobile tự hết popup khi tải lại `my-assignments`.
3. **Operator:**
   - Hiện nhãn `NoResponse` là "Không phản hồi (hệ thống tự rút)" ở danh sách lượt và lịch sử.
   - Audit timeline có `actorRole = "System"` thì hiện "Hệ thống".
   - Thông báo "TỔ KHÔNG PHẢN HỒI…" nên mở sự cố để điều xe thay thế.

## 53. Cập nhật 25/11/2026: ẩn công tắc "Tự động gửi SMS" (tài liệu đã bỏ SMS)

Backend không có SMS gateway, luồng SOS cũng không đọc `ice.autoSendSmsOnSos`, nên công tắc này hiện chỉ lưu giá trị và không có tác dụng. Tài liệu Capstone đã bỏ toàn bộ chức năng SMS.

1. **Mobile `ProfileScreen.tsx`:** bỏ khối "Toggle: Auto Send SMS GPS" và badge `profile.badge_sms_on/off`.
2. **Mobile `ProfileEditModal.tsx` (tab 3):** bỏ công tắc "Tự động gửi SMS toạ độ khi bấm SOS". Giữ danh sách liên hệ ICE.
3. Trường `autoSendSmsOnSos` / `smsTemplate` trong `types/profile.ts`, `types/user.ts`, `useProfileStore.ts` có thể để nguyên (không gây lỗi) hoặc xóa cùng lúc.

## 54. Cập nhật BE 25/11/2026: cảnh báo Citizen mặc định bật và vùng phục vụ realtime

- Citizen incident alerts default to enabled / Cảnh báo Citizen mặc định bật. Migration `20261125090000_EnableCitizenIncidentAlertsByDefault` bật cấu hình cũ đang tắt một lần và ghi mốc UTC bền vững; giữ mốc của cấu hình đã bật hợp lệ. Không đổi mốc mỗi lần đọc/restart. Admin vẫn có thể tắt sau migration; chỉ các xác nhận/Staff tiếp nhận từ mốc bật mới đủ điều kiện thông báo.
- `ReceiveSettingsChanged` trên `/hubs/incidents`: `key == "serviceArea"` được gửi một lần tới mọi kết nối, gồm Citizen; từ mục 65, `citizenIncidentAlerts` cũng được phát công khai, các key khác giữ phạm vi Operator/Admin. Citizen nhận sự kiện thì gọi lại API công khai `GET /api/settings/service-area` và vẽ lại vùng trên bản đồ. Tải lại cấu hình khi reconnect để bù sự kiện bị lỡ. BE không tự vẽ giao diện.


## 55. Cập nhật 25/11/2026: SOS audio chỉ dùng một nội dung description

**BE đã gộp text, Web/Mobile cần đổi payload/UI.** Người dân nói hoặc nhập vào **cùng một ô mô tả**; kết quả STT điền vào ô đó để kiểm tra/chỉnh sửa. Không tạo thêm ô transcript, không gửi text trong audio metadata.

1. Upload ảnh như cũ; audio qua `POST /api/media/upload` (file <=5 MiB, >0–30 giây). Giữ `uploadToken`; audio chỉ gửi `audioAttachments: [{ uploadToken }]`. Không đưa URL audio vào mediaUrls; không đổi đuôi WebM thành MP3 giả.
2. Tạo SOS: gửi toàn bộ nội dung trong **description <=4000 ký tự**. Bổ sung sau SOS: dùng **note <=4000** hiện có. Không gửi `audioAttachments[].transcript` (API mới sẽ trả 400); không tự cắt nội dung. Mỗi request tối đa 1 audio, 5 attachment tổng cộng.
3. Preview qua `POST /api/media/audio/preview-url` với `{ uploadToken }`. Đã gắn vào ca: `GET /api/incidents/{id}/audio/{mediaId}/playback-url`; audio supplement dùng `/api/incidents/{id}/supplements/{supplementId}/audio/{mediaId}/playback-url`. Phát `data.url`, hết hạn 5 phút thì gọi lại BE. URL gốc là private asset, không dùng trực tiếp.
4. Operator/Staff đọc **description/note**, nghe file từ metadata mediaItems/audioAttachments. Response audio không còn transcript/transcriptionStatus. Nhóm theo dõi sự cố chỉ nhận event supplement có ID/thời gian; phải refetch API nếu có quyền, không render event như nội dung đầy đủ. Người báo trùng không đọc mô tả/audio của người báo gốc.
5. Qwen dùng ảnh + description, YOLO chỉ dùng ảnh. Audio không có description => manual với mã `audio-description-unavailable`; chỉ audio không ảnh => Pending. Bổ sung không tự phát lại lệnh điều phối. Nội dung ghi âm không lên bản đồ Citizen.
6. Dừng tracks/recorder khi đóng modal, giữ dữ liệu nếu upload lỗi. Không cấp micro/STT lỗi vẫn cho nhập mô tả hoặc gửi audio để Operator nghe. BE không tự ghi âm/chụp hay chuyển lời nói thành chữ.

Contract và Swagger: xem phần **Audio Evidence** trong `API_DOCUMENTATION.md`; kịch bản trong `SOS_AUDIO_EVIDENCE_TESTING.md`. Migration audio ban đầu: `20261125141313_AddIncidentAudioEvidence`; migration gộp nội dung: `20261125154731_UnifyIncidentDescription` (giữ dữ liệu text cũ trước khi bỏ cột).

## 56. Cập nhật 25/11/2026: độ chính xác GPS trên mobile (theo nhận xét tài liệu)

Tài liệu chốt mục tiêu **≤ 20 m ngoài trời**. Mobile hiện chưa đạt được:

1. **`location.service.ts`: dùng độ chính xác cao khi báo SOS.**
   - Đổi `Location.Accuracy.Balanced` sang `Location.Accuracy.High` (hoặc `BestForNavigation`) khi lấy vị trí để gửi SOS.
   - Không dùng `getLastKnownPositionAsync()` làm vị trí cuối nếu nó cũ hơn ~30 s.
2. **Không âm thầm dùng tọa độ mặc định FPT Station** khi không có quyền hoặc lấy vị trí lỗi.
   - Hiện tại SOS có thể gửi đi với tọa độ giả mà người báo không biết.
   - Cần báo "Không lấy được vị trí" và cho người báo chọn trên bản đồ hoặc nhập địa chỉ, giống web `SosModal`.
   - Giữ fallback ngoài Việt Nam chỉ cho emulator / dev.
3. **Hiện độ chính xác cho người báo:** nếu `coords.accuracy > 20` m thì hiện "Vị trí chưa chính xác (±X m)" và cho chỉnh trên bản đồ.
4. **(Tùy chọn) gửi `accuracy` (mét) lên backend.** Cần thêm trường ở DTO tạo sự cố; báo backend nếu làm.
5. **Bỏ chữ "Độ chính xác GPS cao"** ở `MapboxView.tsx` (popup vị trí người dùng), hoặc thay bằng giá trị ±X m thật.

## 57. Cập nhật 25/11/2026: Guest SOS bắt buộc số điện thoại gọi lại (chỉ kiểm tra ở mobile)

Tài liệu chốt: Guest phải có SĐT gọi lại. **Backend không đổi**: `ReporterPhone` vẫn tùy chọn, nên mobile tự kiểm tra.

1. **`LoginScreen.handleGuestSosBypass`:** trước khi vào `Main`, mở hộp nhập "Số điện thoại gọi lại".
   - Bắt buộc nhập, kiểm tra bằng `isValidPhoneNumber` (10 số, đầu 03 / 05 / 07 / 08 / 09).
   - Lưu vào storage, VD key `GUEST_CALLBACK_PHONE`.
   - Đã có số lưu sẵn thì không hỏi lại, nhưng cho sửa.
2. **`HomeScreen` (`handleSosSend*`) và `SafetyMapScreen`:** khi không đăng nhập, lấy `reporterPhone` từ `GUEST_CALLBACK_PHONE`.
   - Nếu vẫn chưa có số (Guest vào app bằng đường khác), mở hộp nhập SĐT trước khi gửi.
   - Có số rồi thì giữ nguyên thao tác giữ nút 2 giây, không hỏi thêm.
3. **Người đã đăng nhập mà hồ sơ chưa có SĐT:** hiện gợi ý thêm SĐT (giống web `CitizenPhoneModal`), **không chặn** gửi SOS.
4. Khi Guest đăng nhập hoặc đăng ký thì có thể xóa `GUEST_CALLBACK_PHONE`, hoặc điền sẵn số này vào form đăng ký.

## 58. Cập nhật 25/11/2026: ưu tiên hotline Trung tâm / trạm Khu CNC trước 114 / 115 (theo nhận xét tài liệu)

Quy định: **trong vùng phục vụ**, nút gọi khẩn luôn đưa hotline của trạm đang xử lý (`Station.PhoneNumber`) hoặc hotline chung của Trung tâm lên trước. 114 / 115 / 113 chỉ là lựa chọn phụ. **Ngoài vùng phục vụ** thì giữ 114 / 115 như hiện tại (`OutOfServiceAreaModal`).

1. **Mobile `CitizenTrackingModal.handleCallHotline`:** dự phòng khi trạm chưa có SĐT nên là hotline Trung tâm, không phải `'114'`.
2. **Mobile `SosSuccessModal` (nút "GỌI ĐIỀU PHỐI CỨU HỘ"):** gọi hotline trạm hoặc Trung tâm; nếu chưa có trạm thì gọi hotline Trung tâm.
3. **Mobile, gửi SOS khi mất mạng:** hiện nút gọi hotline Trung tâm trước, 114 / 115 bên dưới.
4. **Web `sos.ts`:**
   - `createError`, `cooldownWaitError`: đổi "gọi ngay 114/115" thành "gọi tổng đài Trung tâm điều phối Khu CNC ({{hotline}})", 114 / 115 để phụ.
   - `outOfAreaMessage`: giữ 114 / 115.
5. **Web footer trang chủ (`landing.ts` `footerFire114`…):** thêm dòng hotline Trung tâm Khu CNC lên đầu, 113 / 114 / 115 bên dưới.
6. **Hotline chung của Trung tâm:** hiện chưa có trong cấu hình. Trước mắt có thể đặt hằng số ở FE / mobile, hoặc dùng SĐT trạm chính. Nếu muốn Admin cấu hình được thì báo backend thêm khóa setting (VD `contact.commandCenterHotline`) và trả về qua API cấu hình công khai.

## 59. Cập nhật 25/11/2026: bỏ tự hủy 24h, thay bằng cờ "Quá hạn – cần rà soát" (BR-09)

**Backend đã đổi:**
- `IncidentStaleReviewWorker` (thay `IncidentAutoExpireWorker`) quét mỗi giờ. Sự cố **chưa xác minh** quá `dispatch.autoExpireHours` giờ (mặc định 24; trạng thái Pending / AiProcessing / AiProcessed / Escalated chưa xác minh) **không bị hủy nữa**. Thay vào đó:
  - gán `incident.staleFlaggedAt` (một lần);
  - ghi audit `StaleFlagged` (actor `System`);
  - gửi thông báo `Escalation`, ưu tiên cao, tới Operator trạm phụ trách + Admin, tiêu đề "SỰ CỐ QUÁ HẠN – CẦN RÀ SOÁT";
  - phát SignalR `IncidentUpdated`.
- `IncidentResponseDto` có thêm `staleFlaggedAt` (DateTime?) và `isStale` (bool).
- Lý do hủy `AutoExpired` chỉ còn trong dữ liệu cũ.

**Web cần làm:**
1. **Hàng đợi Operator / Incident Detail Drawer:** khi `isStale = true`, hiện nhãn đỏ / cam "Quá hạn – cần rà soát" (EN: "Overdue – review required"), tooltip "Chưa xác minh sau {giờ} giờ, đánh dấu lúc {staleFlaggedAt}".
2. **Audit timeline:** nhãn cho action `StaleFlagged`: "Hệ thống đánh dấu quá hạn" / "Flagged as overdue by the system".
3. **Admin → Settings → Dispatch** (`DispatchSettingsSection`, i18n `admin.settings.dispatch.autoExpire*`, `admin/monitoring.ts autoExpireHours`): đổi nhãn. Khóa API giữ nguyên `autoExpireHours`.
   - VI: "Đánh dấu quá hạn sự cố chưa xác minh"; gợi ý: "Sự cố chưa được Operator duyệt quá thời gian này sẽ được đánh dấu cần rà soát và cảnh báo Operator + Admin; hệ thống không tự hủy ({{min}}–{{max}} giờ)."
   - EN: "Flag unverified incidents as overdue"; "Incidents not verified within this time are flagged for review and Operators and Administrators are alerted; they are never cancelled automatically ({{min}}–{{max}} hours)."
4. `data/incidentMock.ts` nhãn `AutoExpired: 'Tự hủy do quá hạn'`: giữ để hiển thị dữ liệu cũ.
5. **(Tùy chọn)** Bộ lọc "Quá hạn" trên hàng đợi.

## 60. Cập nhật 25/11/2026: tổ đã nghiệm thu nhưng màn hình Citizen (người báo + người báo trùng) vẫn "đang xử lý"

**Backend đã đúng, đã kiểm tra DB:** khi tổ cuối cùng nghiệm thu, sự cố chuyển `Completed`. Ví dụ SC-261125-0002, 0004, 0006 đều `Completed`; các báo cáo trùng 0003 và 0007 có `linkedToIncidentStatus = Completed` trong `GET /incidents/my-reports`.
- Sửa thêm 1 chỗ: `GET /dispatch/tracking/incident/{id}` với sự cố đã đóng/hủy mà không có lượt nào `Completed` (Operator đóng tay, xe bị thu hồi) trước trả `dispatchStatus = "PendingDispatch"`, khiến mobile hiện "Đang xử lý". Giờ trả `dispatchStatus = "Completed"` hoặc `"Cancelled"` theo `incidentStatus`.
- Người báo trùng **không nhận push tiến độ** (theo thay đổi của nhóm), nên màn hình của họ phải tự cập nhật qua API/SignalR như dưới đây.

**Lỗi ở FE (cần sửa):**
1. **Web `CitizenLiveTrackingMapModal.tsx`:**
   - Nghe `ReceiveAssignmentStatus` trên `incidentHubService` nhưng chỉ gọi `SubscribeIncident` trên `trackingHubService`. Nhóm theo dõi sự cố của 2 hub là khác nhau, nên người dân **không bao giờ nhận** `ReceiveAssignmentStatus` / `ReceiveIncidentStatus`. Cần gọi thêm `incidentHubService.invoke('SubscribeIncident', incident.id)` (và `UnsubscribeIncident` khi đóng), đồng thời nghe `ReceiveIncidentStatus` → gọi `fetchTracking(true)`.
   - Trạng thái sự cố đang lấy từ prop `incident.status` (giá trị lúc mở modal, không đổi). Hãy dùng `trackingData.incidentStatus` sau mỗi lần tải.
   - Nhãn trạng thái chưa xử lý `dispatchStatus = "Completed"` / `"Cancelled"` / `"PendingDispatch"` nên rơi vào "Đang điều xe". Cần thêm nhãn "Đã hoàn thành", "Đã hủy" và "Đang chờ đội nhận lệnh".
   - Mở theo dõi sự cố gốc cho người báo trùng (`{...incident, id: linkedToIncidentId}`): đang mang theo `status = "Cancelled"` của báo cáo trùng. Hãy lấy trạng thái từ API tracking hoặc `linkedToIncidentStatus`.
2. **Web `CitizenReportsModal.tsx` và mobile `MyReportsScreen.tsx`, banner báo cáo trùng:**
   - Câu "Báo cáo đã đóng do trùng với sự cố **đang xử lý**" đang viết cứng. Hãy dùng `linkedToIncidentStatus` (và `linkedToIncidentCode`) từ `my-reports`: `Completed` → "Sự cố gốc {code} đã được xử lý xong"; `Cancelled` → "Sự cố gốc đã bị hủy"; còn lại → "đang xử lý".
   - Mobile đang bỏ mất trường này khi map `getMyReports`, cần giữ lại `linkedToIncidentStatus` / `linkedToIncidentCode`.
3. **Danh sách "Báo cáo của tôi"** (web và mobile) không tự tải lại khi sự cố đổi trạng thái. Nên tải lại khi nhận `ReceiveNotification` có `incidentId` trùng, hoặc khi màn hình được focus lại; mobile cũng chưa có SignalR (xem mục 51).
4. **Mobile `CitizenTrackingModal`:** đang polling 5 giây, chỉ cần dừng polling khi `incidentStatus` là `Completed` hoặc `Cancelled`. Cách lấy nhãn hiện tại (`dispatchStatus || incidentStatus`) sẽ đúng sau bản sửa backend.

## 61. Cập nhật 26/11/2026: rà lại realtime web sau khi pull develop (commit f1338c0)

**Đã xong (cảm ơn FE):**
- Theo dõi sự cố của citizen chuyển sang `HeroRadarMap`: `SubscribeIncident` trên cả `/hubs/incidents` và `/hubs/tracking`, đăng ký lại khi kết nối lại, xử lý `Completed` / `Cancelled`. Mục 60 ý 1 đã xong.
- `CitizenReportsModal` nghe `ReceiveIncidentStatus`, tải lại khi kết nối lại và dùng `linkedToIncidentStatus`. Mục 60 ý 2 và ý 3 phía web đã xong.
- Hub tự kết nối lại khi tab được mở lại hoặc có mạng trở lại (`visibilitychange`, `online`). Operator (`DispatchContext`), thông báo và trang xe đều tải lại khi kết nối lại.

**Còn thiếu:**
1. **Mục 47, quan trọng khi demo:** `AuthContext.logout()` / `login()` vẫn không ngắt hub. `incidentHubService.start()` dùng lại kết nối cũ nếu chưa `Disconnected`, nên đăng nhập tài khoản khác trên cùng tab vẫn nhận sự kiện của tài khoản trước. Cần thêm `reset()` (gọi `connection.stop()` ngay, xóa `connection` / `startPromise` / `registeredEvents`) cho cả 2 hub và gọi khi logout / login.
2. **Mục 52, staff bị rút lệnh:** `useStaffMission.onAssignmentStatus` chưa xử lý `status = "Rejected"`. Khi polling không còn lượt đang chạy thì chỉ `setActiveMission(null)` mà không đóng popup (`pendingMission` / `isAlertOpen`) và không tắt còi. Cần: `Rejected` (nhất là `rejectionReason = "NoResponse"`) hoặc polling không còn lượt `Dispatched` thì `setPendingMission(null)`, `setIsAlertOpen(false)`, `staffAudioService.stopEmergencySiren()` và hiện toast "Lệnh đã bị rút".
3. **Staff chưa tải lại khi kết nối lại** (đang polling 15 giây). Nên thêm `incidentHubService.onReconnected(() => fetchMyAssignments(true))` để sau khi Render ngủ dậy không phải chờ.

## 62. Tổng hợp 26/11/2026: realtime còn thiếu và cách đưa toàn bộ tính năng sang realtime

**Hiện trạng backend:** có 24 sự kiện SignalR (`RealtimeContract`) cho sự cố, điều phối, xe (trạng thái, vị trí), tổ, cấu hình, thông báo, ùn tắc, yêu cầu hiện trường, bổ sung, leo thang, AI tự điều phối, bản đồ citizen. **Chưa phát sự kiện** cho dữ liệu quản trị: trạm, tài khoản (tạo/sửa/xóa), thiết bị, danh mục loại xe / loại sự cố / kế hoạch điều xe, số bị chặn, sửa thông tin xe (biển số, loại, tạo/xóa). Backend đề xuất bổ sung một sự kiện chung `ReceiveDataChanged` (xem cuối mục).

**Hiện trạng web:**

| Khu vực | Realtime | Còn thiếu |
|---|---|---|
| Operator (mọi trang dùng `useDispatchStore`) | Đủ, nghe 20 sự kiện, tải lại khi kết nối lại | Không |
| Citizen (`HomePage`, `HeroRadarMap`, `CitizenReportsModal`) | Đủ, có `SubscribeIncident` + tải lại khi kết nối lại | Không |
| Staff (`useStaffMission`) | Nghe lệnh mới, trạng thái, yêu cầu hiện trường, ùn tắc, bổ sung, cập nhật sự cố; polling 15 giây | Chưa xử lý `Rejected` / `NoResponse` (popup + còi không tắt, mục 52); chưa tải lại khi kết nối lại; chưa nghe `ReceiveTeamChanged` (bị chuyển tổ / xe đổi tổ) và `ForceLogout` |
| Admin: Tổng quan, Báo cáo, Báo cáo nghiệm thu, Tài khoản, Citizen, Trạm, Thiết bị, Loại xe, Loại sự cố, Số bị chặn, Nhật ký, Cấu hình | **Không có realtime, không polling** (trang Xe admin đã có) | Phải F5 mới thấy thay đổi |
| Đổi tài khoản trên cùng tab (mục 47) | Đã sửa trong working tree FE (chưa commit) | Commit / review |

**Hiện trạng mobile:** **chưa có SignalR** (`@microsoft/signalr` chưa có trong `package.json`), và **không có push** vì DB không có `FcmToken` nào, tức app chưa đăng ký FCM. Màn hình chính của staff (`StaffDashboardScreen`) **không polling**: lệnh mới chỉ hiện khi kéo để tải lại, nên khi demo trên mobile sẽ không có còi báo lệnh. Chỉ theo dõi xe citizen, bản đồ an toàn và tổng quan sự cố của staff có polling.

### Cách làm chung cho mọi màn hình (web và mobile)

1. **Sự kiện chỉ là tín hiệu "dữ liệu đã đổi" → gọi lại API.** Không tự ghép dữ liệu từ payload, trừ vị trí xe (đẩy liên tục, dùng trực tiếp).
2. **Một hook chung** `useLiveQuery(fetcher, { events, match })`:
   - gọi `fetcher` khi mount;
   - gọi lại (gộp 300–500 ms) khi nhận một trong `events` thỏa `match(payload)`;
   - gọi lại khi `onReconnected`, khi tab hoặc app quay lại (`visibilitychange` trên web, `AppState` "active" trên mobile) và khi có mạng trở lại;
   - **chỉ polling khi hub không kết nối** (10–15 giây), kết nối lại thì dừng.
3. **Màn hình theo dõi một sự cố** phải `SubscribeIncident(id)` trên cả `/hubs/incidents` và `/hubs/tracking`, và đăng ký lại sau khi kết nối lại.
4. **Chỉ báo kết nối** ở thanh trên ("Đang kết nối lại…") dùng `subscribeStatus`.

### Việc cụ thể

**Web:**
- Staff: xử lý `ReceiveAssignmentStatus` `status = "Rejected"` (đóng popup, tắt còi, toast "Lệnh đã bị rút"); `onReconnected(() => fetchMyAssignments(true))`; nghe `ReceiveTeamChanged` → tải lại tổ và nhiệm vụ; nghe `ForceLogout`.
- Admin Tổng quan / Báo cáo: dùng `useLiveQuery` với `ReceiveNewIncident`, `ReceiveIncidentUpdate`, `ReceiveAssignmentStatus`, `ReceiveRescueUnitStatus` (gộp 2–3 giây để tránh tải lại liên tục).
- Admin danh mục / tài khoản / trạm / thiết bị / số bị chặn: dùng `useLiveQuery` với `ReceiveDataChanged` (khi backend bổ sung) theo `entity`.

**Mobile (ưu tiên cao nếu demo trên mobile):**
- Thêm `@microsoft/signalr` (chạy được trên React Native) với cùng `HubClient` như web: `accessTokenFactory`, `withAutomaticReconnect`, reset khi đổi tài khoản.
- Staff dashboard: nghe `ReceiveJobAssigned` / `ReceiveAssignmentStatus` → `getMyAssignments(true)` và bật `EmergencyAlertModal`. Nếu chưa kịp làm SignalR thì tối thiểu polling 5 giây và tải lại khi `AppState` chuyển sang "active".
- Citizen: `SubscribeIncident` cho sự cố đang theo dõi; "Báo cáo của tôi" tải lại khi có `ReceiveIncidentStatus` / `ReceiveNotification`.
- Đăng ký FCM token (`PUT /api/users/fcm-token`) sau khi đăng nhập để có push khi app ở nền.

### Backend đề xuất bổ sung (chờ xác nhận)

`ReceiveDataChanged { entity, action, id, stationId }`:
- `entity`: `Station`, `User`, `RescueUnit`, `Equipment`, `UnitType`, `IncidentType`, `DispatchPlan`, `BlockedNumber`.
- `action`: `Created`, `Updated`, `Deleted`.
- Phát cho Admin và Operator của trạm liên quan (danh mục dùng chung thì gửi mọi Operator). Các sự kiện hiện có giữ nguyên.

## 63. Cập nhật 26/11/2026: mỗi xe một nguồn GPS, chặn tọa độ nhảy, xe tự về trạm

### Vấn đề

Xe 36A-111333 (trạm KCN) đang ở hiện trường cách trạm khoảng 0,3 km thì bị ghi vị trí cách trạm 11,2 km: máy đang đăng nhập tài khoản staff gửi GPS thật của nó. Trước đây mọi thành viên của tổ đang mở màn hình nhiệm vụ đều gửi GPS cho cùng một xe, bản gửi sau cùng được ghi. Nếu một người không ngồi trên xe, vị trí xe nhảy qua lại giữa hai nơi.

### Backend đã đổi (`PUT /api/rescue-units/{id}/location` và `TrackingHub.UpdateLocation`)

Ba quy tắc đầu chỉ áp dụng cho RescueStaff. Operator và Admin (trình giả lập GPS ở bản dev) vẫn gửi tự do.

1. **Chỉ thành viên của tổ giữ lượt phân công đang chạy của xe được gửi.** Tổ lấy từ lượt phân công, nếu trống thì lấy tổ của xe. Nếu cả hai đều chưa có tổ thì nhân viên cùng trạm được gửi. Người khác gửi bị từ chối:
   - REST trả **403**.
   - SignalR ném `HubException` với nội dung "Bạn không thuộc tổ đang phụ trách xe này nên không được gửi vị trí của xe." (bản EN: "You are not on the team responsible for this vehicle, so you cannot send its location.").
2. **Mỗi lượt phân công chỉ có một nguồn GPS.**
   - Người bấm nhận lệnh luôn được ưu tiên.
   - Thành viên khác chỉ được làm nguồn khi nguồn hiện tại im lặng quá 30 giây (máy hết pin, mất mạng).
   - Bản gửi bị bỏ qua **vẫn trả thành công** (200, hoặc SignalR không lỗi), chỉ không được ghi. Client không cần xử lý gì thêm.
3. **Bỏ tọa độ nhảy:** mẫu GPS dịch chuyển quá 0,3 km với vận tốc suy ra trên 200 km/h so với mẫu trước bị bỏ qua và ghi log cảnh báo. Nếu xe thật sự đã ở chỗ mới thì sau một lúc vận tốc suy ra giảm dưới ngưỡng và mẫu sẽ được nhận lại.
4. **Xe tự về trạm:**
   - Khi tổ nghiệm thu (xe vào hồi sức), vị trí xe được đặt về tọa độ trạm.
   - Khi lượt bị hủy, hoặc sự cố bị hủy, lúc xe **đã xuất phát hoặc đang ở hiện trường**, vị trí xe cũng được đặt về tọa độ trạm.
   - Sự kiện `ReceiveRescueUnitStatus` phát sau đó mang tọa độ trạm. Bản đồ chỉ cần lấy `latitude/longitude` trong sự kiện này để cập nhật vị trí xe.

Sau khi có backend mới, trình giả lập GPS ở chế độ "Về trạm" phần lớn không còn cần dùng.

### Web (`emergency-dispatch-frontend`)

- `src/pages/staff/hooks/useStaffMission.ts:837-896`: hiện web gửi GPS 4 giây một lần **từ lúc nhận lệnh tới lúc hoàn thành**. Nên:
  - Chỉ gửi khi `activeMission.status` là `en_route` hoặc `on_scene`. Lúc mới nhận lệnh xe vẫn ở trạm, gửi GPS của laptop sẽ kéo xe đi nơi khác.
  - Khi `getCurrentPosition` lỗi thì **không gửi**. Hiện code đang gửi lại `activeMission.vehicleLat/Lng`, tức tọa độ cũ, làm nguồn chính "còn sống" mà không có dữ liệu thật.
  - Nhận lỗi 403 hoặc `HubException` "không thuộc tổ" thì dừng vòng gửi, không gửi lại mỗi 4 giây.
- Khi demo bằng laptop, đặt vị trí giả trong Chrome DevTools → More tools → **Sensors → Location**, đặt gần trạm hoặc hiện trường. Nếu không, GPS của laptop sẽ thành vị trí xe.
- Bản đồ operator và citizen: khi nhận `ReceiveRescueUnitStatus` có `latitude/longitude` thì cập nhật marker xe. Kiểm tra lại xem đang lấy tọa độ từ sự kiện này chưa, hay chỉ cập nhật theo `ReceiveRescueUnitLocation`.

### Mobile (`emergency-dispatch-mobile`)

- **Mobile hiện chưa gửi được GPS.** `src/screens/staff/IncidentOverviewScreen.tsx:337` lấy `user?.rescueUnitId`, nhưng hồ sơ người dùng backend trả về không có trường này, nên `unitId` luôn rỗng và vòng gửi không chạy. Sửa: lấy mã xe từ lượt phân công đang làm (`assignment.rescueUnitId`). Nếu không có thì lấy từ `GET /api/users/my-team` (`MY_TEAM`), trường `myTeamRescueUnitId` (hoặc `myTeamRescueUnitIds[0]`).

  ```ts
  const unitId = activeAssignment?.rescueUnitId ?? myTeam?.myTeamRescueUnitId;
  ```
- Giữ điều kiện chỉ gửi khi đang di chuyển hoặc đang ở hiện trường (`en_route` / `on_scene`). Nên rút chu kỳ từ 15 giây xuống khoảng 5 giây để citizen thấy xe di chuyển mượt hơn.
- Nhận 403 thì dừng gửi.

## 64. Cập nhật 26/11/2026: audio trong lịch sử báo cáo không lẫn ảnh/video

- `GET /api/incidents/my-reports`: `mediaUrls` chỉ có ảnh/video chưa xóa; trường mới `mediaItems` có metadata media của chính báo cáo, gồm `id`, `mediaType`, `mimeType`, `publicId`, `fileSizeBytes`, `durationSeconds` và URL gốc. Không có media thì trả `[]`.
- Citizen nghe lại audio: lấy `mediaItems` có `mediaType = Audio` (giá trị enum 2), gọi `GET /api/incidents/{item.id}/audio/{media.id}/playback-url` rồi phát `data.url`. Link hết hạn thì gọi lại. Không phát URL private từ metadata; không gọi API này cho ảnh/video.
- Báo cáo đã gom/xác nhận trùng: dùng `item.id` của báo cáo chính người dùng gửi để nghe audio của mình. `linkedToIncidentId` dùng theo dõi sự cố gốc; không dùng để phát audio của báo cáo và không được lấy audio của người báo gốc.
- `GET /api/incidents/{id}/linked-reports`: `mediaUrls` chỉ có ảnh/video chưa xóa; frontend không tạo thumbnail ảnh/video cho audio. Không thay đổi quyền nghe audio, không tạo link phát công khai. Không cần migration.

## 65. Cập nhật 26/11/2026: Admin cấu hình thời gian chờ gửi SOS

- GET `/api/settings/citizen-incident-alerts` yêu cầu JWT đăng nhập, bao gồm Citizen/RescueStaff/Operator/Admin; Guest nhận 401. Lấy `data.values.reportCooldownMinutes` (số nguyên 0–60; JSON cũ mặc định 3). Client chỉ tải cấu hình sau khi có phiên đăng nhập hợp lệ.
- PUT vẫn chỉ Admin: `{ "enabled": true, "reportCooldownMinutes": 3 }`. Ngoài khoảng 0–60 bị từ chối 400. `enabled` là công tắc thông báo khu vực, không tắt/bật cooldown.
- `reportCooldownMinutes = 0`: bỏ bước giới hạn chờ giữa các báo cáo đang hoạt động của cùng tài khoản/số điện thoại. Blacklist, rate limit HTTP, idempotency và gom trùng vẫn áp dụng. Khi > 0, BE trả 429 nếu có báo cáo đang hoạt động trong cửa sổ đó, thông báo dùng số phút cấu hình và có vi/en.
- Giữ sự kiện `ReceiveSettingsChanged` key `citizenIncidentAlerts`; BE gửi một lần tới mọi kết nối để Citizen nhận được. Khi nhận sự kiện, client đã đăng nhập gọi lại GET rồi cập nhật cooldown. Tải lại sau đăng nhập, khi mở app với phiên hợp lệ hoặc reconnect. Guest không đọc được GET; xử lý 401 theo luồng đăng nhập. Không coi việc không nhận event là giá trị mặc định không thay đổi.
- Không cần migration; không làm đổi mốc `EnabledFromUtc` khi chỉ chỉnh cooldown và giữ trạng thái Enabled. Không dùng cooldown để tính lại mốc phát cảnh báo hoặc gửi bù sự cố cũ.

## 66. Cập nhật 27/11/2026: hàng đợi Operator tối đa 200 mục + header X-Total-Count

**Backend đã đổi.** Load test cho thấy `GET /api/incidents/queue` tải toàn bộ sự cố chưa xác minh kèm media và JSON AI. Với khoảng 6.500 sự cố chờ, 50 Operator làm mới cùng lúc làm API hết 1 GB RAM và dừng hẳn.

- `GET /api/incidents/queue` nay chỉ trả **tối đa 200 mục ưu tiên cao nhất**, vẫn đúng thứ tự FR-OP-02. Hình dạng JSON không đổi (`data` vẫn là mảng).
- Tổng số mục chờ xác minh thật nằm ở header **`X-Total-Count`** (đã thêm vào CORS `WithExposedHeaders`).
- Hàng đợi AI không còn làm SOS phải chờ khi đầy. Thay đổi này chỉ ở backend, FE không cần làm gì.

### Web (`emergency-dispatch-frontend`)

- `src/services/incidentService.ts:168` (`apiClient.get('/Incidents/queue')`): đọc thêm `response.headers['x-total-count']`, trả về cùng danh sách.
- Badge, bộ đếm "đang chờ" và tiêu đề hàng đợi: dùng `X-Total-Count`, **không dùng `data.length`**. Khi có hơn 200 mục, `data.length` dừng ở 200.
- Nếu `X-Total-Count` > số mục đang hiển thị, ghi một dòng ở cuối danh sách, ví dụ: "Đang hiển thị 200 / 1.234 sự cố ưu tiên cao nhất. Xử lý bớt để thấy các sự cố còn lại". Để tìm sự cố cụ thể, dùng `GET /api/incidents?statuses=...&page=` (có phân trang).
- `src/context/DispatchContext.tsx`: khi sự cố mới đến qua SignalR, vẫn chèn vào danh sách như hiện tại và tăng tổng đếm thêm 1.

### Mobile

Không dùng endpoint này, không cần làm gì.

## 64. Cập nhật 28/11/2026: tổ cứu hộ báo sự cố hiện trường và tự nhận xử lý

### Nghiệp vụ

Nhân viên cứu hộ đang ở ngoài (tuần tra, trên đường về trạm...) phát hiện sự cố thì bấm "Báo sự cố hiện trường":
- Sự cố được gửi lên trung tâm.
- **Tổ của người báo nhận xử lý luôn**, xe của tổ chuyển sang **"Đang ở hiện trường"**.
- Operator của trạm thấy ngay sự cố này và biết tổ đó đang bận xử lý sự cố bên ngoài.

Các tính năng cũ giữ nguyên trên sự cố này: Operator điều thêm tổ, tổ gửi yêu cầu chi viện hoặc bổ sung thiết bị, tổ nghiệm thu, Operator hủy sự cố hoặc thu hồi xe.

### API mới: `POST /api/dispatch/field-report` (chỉ RescueStaff)

```json
{
  "title": "Cháy xe máy",
  "description": "Xe máy cháy giữa đường, chưa có người bị thương",
  "latitude": 10.7335,
  "longitude": 106.7192,
  "locationAddress": "Nguyễn Văn Linh, Quận 7",
  "eventType": "FireExplosion",
  "incidentTypeCode": null,
  "severity": "Level2",
  "rescueUnitId": null,
  "mediaUrls": ["https://res.cloudinary.com/..."]
}
```

- Các trường bắt buộc: `latitude`, `longitude`, `locationAddress` và `severity` (Level1–Level3).
- `eventType` và `incidentTypeCode` có ý nghĩa như khi Operator tạo sự cố.
- Tọa độ thường lấy từ GPS của điện thoại hoặc trình duyệt.
- `rescueUnitId` để trống thì backend chọn xe **đang sẵn sàng** gần nhất của tổ. Nếu truyền vào thì xe đó phải thuộc tổ của người báo.
- `mediaUrls` là ảnh hoặc video đã tải lên qua API media hiện có, tối đa 10 tệp.

Kết quả thành công:

```json
{ "incidentId": "...", "incidentCode": "INC-...", "assignment": { "...": "DispatchAssignmentResponseDto, status = OnScene, isSelfDispatched = true" } }
```

Các lỗi có thể trả về:

| Mã | Khi nào |
|---|---|
| 400 | Thiếu hoặc sai dữ liệu. Nhân viên chưa thuộc tổ nào. Tổ không có xe sẵn sàng. Truyền xe của tổ khác. Ảnh không được tải lên qua hệ thống |
| 403 | Không phải RescueStaff đang hoạt động, hoặc chưa được gán trạm |
| 409 | Tổ đang làm nhiệm vụ khác. Khi đó dùng yêu cầu hiện trường để Operator điều tổ khác |

### Dữ liệu backend tạo ra

- **Sự cố:**
  - `source = "RescueTeam"`, giá trị enum mới bằng 6. Có cờ `isFieldReportedByTeam = true`.
  - `status = InProgress`, xác minh ngay theo đánh giá của tổ.
  - `responsibleStationId` là trạm của người báo.
  - `reporterName` và `reporterPhone` là của nhân viên. `reportedByUserId = null`, nên nhân viên không nhận các thông báo dành cho người dân.
- **Lượt phân công:**
  - `status = OnScene`, `dispatchAlgorithm = "FieldSelfDispatch"`, cờ `isSelfDispatched = true`.
  - `assignedByUserId` là nhân viên báo.
  - Lịch sử ghi lần lượt Dispatched → Accepted → OnScene, cùng thời điểm. Người báo được tính là người nhận lệnh, nên cũng là nguồn GPS ưu tiên của xe (§63).
- **Xe:** `status = OnScene`, vị trí đặt bằng vị trí sự cố.

### Realtime và thông báo

- `ReceiveNewIncident`: sự cố mới, có `source` và `isFieldReportedByTeam`.
- `ReceiveAssignmentStatus` với lượt `OnScene`: gửi cho Operator và cho cả tổ.
- `ReceiveRescueUnitStatus` với xe `OnScene`.
- **Không** phát `ReceiveJobAssigned`, nên tổ không bị bật còi hay popup nhận lệnh.
- Operator của trạm và Admin nhận thông báo "TỔ CỨU HỘ BÁO SỰ CỐ HIỆN TRƯỜNG Level2", nội dung: "[mã] Tổ X (tên người báo) phát hiện "…" tại … và đang xử lý tại hiện trường bằng xe …". Mức Level3 thì `highPriority = true`.
- Các thành viên khác của tổ nhận "TỔ ĐÃ NHẬN SỰ CỐ HIỆN TRƯỜNG".

### Web (`emergency-dispatch-frontend`)

- **Staff:** thêm nút "Báo sự cố hiện trường" trên màn hình staff, chỉ hiện khi tổ đang rảnh.
  - Form gồm: loại sự cố (lấy từ `GET /api/incident-types`), mức độ Level1–3, mô tả, địa chỉ (lấy GPS rồi tra ngược địa chỉ như form SOS), ảnh hoặc video (dùng API upload hiện có), và chọn xe nếu tổ có nhiều xe.
  - Gửi `POST /api/dispatch/field-report`. Thành công thì mở thẳng màn hình nhiệm vụ ở bước **"Đang ở hiện trường"**, dùng `assignment` trong kết quả hoặc tải lại `GET /api/dispatch/my-assignments`.
  - Từ đó các nút cũ dùng như bình thường: yêu cầu chi viện, nghiệm thu.
- **Operator:**
  - Thêm nhãn **"Tổ tự phát hiện"** khi `source === "RescueTeam"` (hoặc `isFieldReportedByTeam`) cho sự cố trong danh sách, chi tiết sự cố và bản đồ.
  - Ở lượt phân công có `isSelfDispatched`, ghi "Tổ X tự nhận, đang xử lý tại hiện trường" thay cho "Operator … phát lệnh".
  - Sự cố đến ở trạng thái `InProgress`. Hàng đợi chờ xác minh không cần hiện nó; nó nằm ở danh sách đang xử lý.
  - Nhận `ReceiveNewIncident` có `source = RescueTeam` thì hiện toast hoặc âm báo nhẹ (khác còi SOS) và cập nhật danh sách.
  - Nút "Điều thêm tổ" vẫn dùng `POST /api/dispatch/assign` như cũ. Quy tắc số tổ theo mức độ không đổi: Level1–2 thêm tổ thứ hai phải bật `allowExtraUnits` kèm lý do, hoặc giao theo yêu cầu chi viện.
  - Danh sách tổ và xe: tổ có lượt `isSelfDispatched` đang chạy thì hiển thị "Đang xử lý sự cố bên ngoài (mã sự cố)".
- **Hiển thị nguồn:** thêm bản dịch cho giá trị nguồn mới, `RescueTeam` là "Tổ cứu hộ phát hiện" / "Rescue team (field)". Form Operator tạo sự cố **không** được có lựa chọn này, vì backend sẽ trả 400.

### Mobile (`emergency-dispatch-mobile`)

- Làm giống web staff: thêm nút và form "Báo sự cố hiện trường" trên màn hình chính của staff, lấy GPS bằng `expo-location`, gửi `POST /api/dispatch/field-report`, thành công thì vào `IncidentOverviewScreen` ở bước `on_scene`.
- Thêm bản dịch cho `RescueTeam` ở những chỗ đang hiển thị `source`.

## 67. Cập nhật 28/11/2026: Admin web chưa nhận cảnh báo leo thang

Backend không đổi. Khi sự cố leo thang, backend gửi `ReceiveEscalationAlert` và `ReceiveIncidentUpdate` tới nhóm `admins`, và tạo Notification cho Admin. Cấp 2 gửi tới nhóm `operators`, nhóm này cũng có Admin. Doc (BR-16, BR-17) ghi Admin nhận cảnh báo ưu tiên cao. Hiện `AdminLayout` không bọc `DispatchProvider`, nên web Admin không mở kết nối hub, không phát bíp/còi và không có chuông thông báo.

### Frontend (`emergency-dispatch-frontend`)

- Trong `AdminLayout`: mở kết nối `/hubs/incidents`, dùng chung `incidentHubService`, không cần cả `DispatchProvider`.
  - Nghe `ReceiveEscalationAlert`. Cấp 1 thì toast đỏ + `staffAudioService.playPriorityBeep()`. Cấp 2 thì toast + `playEmergencySiren()` trong 4 giây, giống Operator.
  - Bấm toast thì mở chi tiết sự cố hoặc nhật ký leo thang.
- Thêm chuông thông báo vào `AdminTopbar`, dùng `useNotifications`. Hook này phải nghe `ReceiveNotification` trên kết nối hub của Admin, vì hiện nó dựa vào hub do `DispatchProvider` mở.

## Mật khẩu tối thiểu 8 ký tự (backend đổi 04/12/2026)

Backend đã nâng mức tối thiểu từ 6 lên 8 ký tự cho đăng ký (`POST /api/auth/register`), đổi mật khẩu, đặt lại mật khẩu và Admin tạo tài khoản. Mật khẩu ngắn hơn bị trả 400 với thông báo "Mật khẩu tối thiểu 8 ký tự" / "Password must be at least 8 characters". Đăng nhập không đổi: tài khoản cũ có mật khẩu 6–7 ký tự vẫn đăng nhập được.

Web:
- `src/pages/auth/RegisterPage.tsx`: dòng 42 `password.length < 6` → `< 8`; dòng 229 `minLength={6}` → `minLength={8}`; sửa chuỗi i18n báo lỗi tương ứng thành 8 ký tự.
- `src/components/profile/UserProfileModal.tsx`: dòng 293 `newPassword.length < 6` → `< 8`; dòng 937 `minLength={6}` → `minLength={8}`; sửa chuỗi i18n.
- Form Admin tạo tài khoản và form đặt lại mật khẩu (nếu có kiểm tra độ dài): đổi sang 8.

Mobile:
- `RegisterScreen.tsx` đã kiểm tra `< 8`, giữ nguyên.
- `LoginScreen.tsx` dòng 180 `password.length < 6`: nên bỏ kiểm tra độ dài ở màn đăng nhập (hoặc giữ 6) để tài khoản cũ vẫn đăng nhập được; không đổi lên 8.
- Màn đổi mật khẩu / quên mật khẩu (nếu có kiểm tra độ dài): đổi sang 8.

---

## Bắt buộc xác thực OTP email trước khi đăng nhập (backend đổi 10/12/2026)

Backend:
- `POST /api/auth/register` không còn trả token: `accessToken` và `refreshToken` là chuỗi rỗng, chỉ có `user` (với `isEmailVerified = false`). Mã OTP vẫn gửi qua email như cũ.
- `POST /api/auth/login`: tài khoản Citizen chưa xác thực email trả 401 với message
  - VI: `Email chưa được xác thực. Vui lòng nhập mã OTP đã gửi tới email để kích hoạt tài khoản.`
  - EN: `Email not verified. Please verify your account with the OTP sent to your email.`
- Tài khoản nhân viên do Admin tạo và tài khoản đăng nhập Google không bị ảnh hưởng.

Web:
- `AuthContext.register` đã có `if (res.data.accessToken)` nên không lưu session rỗng, không cần sửa.
- `LoginPage.tsx` (khoảng dòng 79) đã mở `VerifyEmailModal` khi message chứa "xác thực"/"verify", khớp với message mới. Nên kiểm tra modal có nút "Gửi lại mã" (`/auth/resend-verification`) vì mã cũ có thể đã hết hạn 15 phút.

Mobile:
- `RegisterScreen.tsx` đã chuyển sang `OtpVerification` sau khi đăng ký, không cần sửa.
- `LoginScreen.tsx` (khối `catch` của đăng nhập email, khoảng dòng 142): khi message chứa "xác thực" hoặc "verify", điều hướng sang `OtpVerification` với `{ emailOrPhone: email, flow: 'register' }` và gọi `/auth/resend-verification` để gửi mã mới; hiện tại chỉ hiện lỗi.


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

---

## Chỉ đường tránh điểm ùn tắc đã xác nhận (backend đổi 15/12/2026)

Backend:
- Khi Điều phối viên **xác nhận ùn tắc** cho một sự cố (`TrafficJamStatus = Confirmed`), vị trí sự cố đó thành "điểm cần tránh" cho tới khi sự cố xong / hủy / bị gom. Cập nhật sau tối đa 20 giây.
- `GET /api/dispatch/assignments/{id}/route` (dẫn đường cho tổ) và tuyến xe trên màn theo dõi của người dân đã **tự tránh** các điểm này: OSRM xin thêm tuyến thay thế, nếu không có thì đi vòng qua điểm trung gian hai bên điểm ùn tắc. Điểm ùn tắc cách điểm xuất phát / đích dưới 300 m không tránh (thường chính là sự cố xe đang tới).
- `AssignmentRouteDto` thêm 2 trường:
  - `reroutedAroundTrafficJam` (bool): tuyến ngắn nhất đi qua ùn tắc nên đã đổi tuyến.
  - `trafficJamsOnRoute` (int): số điểm ùn tắc tuyến vẫn đi qua; > 0 nghĩa là không có tuyến tránh.
- API mới `GET /api/traffic/avoid-points` (Operator, Admin, RescueStaff): danh sách tối đa 50 điểm `{ incidentId, latitude, longitude, locationAddress, confirmedAt }`.

Mobile (hiện màn nhiệm vụ của tổ tự gọi Mapbox trong `mapbox.service.ts` `getRouteWithDetails`, nên chưa được tránh):
- Cách nên làm: màn dẫn đường của tổ (`IncidentOverviewScreen.tsx` dòng ~303, `IncidentTacticalMap.tsx`, `EmergencyAlertModal.tsx`) lấy tuyến từ `GET /api/dispatch/assignments/{assignmentId}/route?fromLat=&fromLng=` thay vì Mapbox; giữ Mapbox làm dự phòng khi API lỗi.
- Nếu vẫn dùng Mapbox: gọi `/api/traffic/avoid-points`, bỏ điểm cách điểm đi / đích dưới 300 m, thêm vào URL Directions `&exclude=` + các `point(<lng> <lat>)` nối bằng dấu phẩy (encode URL). Kiểm tra lại giới hạn số điểm và profile hỗ trợ trong tài liệu Mapbox Directions trước khi dùng.
- Khi `reroutedAroundTrafficJam = true`: hiện nhãn "Đã đổi tuyến tránh ùn tắc". Khi `trafficJamsOnRoute > 0`: cảnh báo "Tuyến đi qua điểm ùn tắc đã xác nhận".

Web (Operator live map):
- Tuyến vẽ bằng Mapbox (`mapboxService.ts` dòng ~437) cũng chưa tránh. Áp dụng cách tương tự: lấy từ API backend hoặc thêm `exclude=point(...)` từ `/api/traffic/avoid-points`.

---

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

---

## Popup SOS mới phải tắt ở Operator khác khi đã có người nhận ca (ghi 18/12/2026)

Hiện trạng (web Operator):
- Khi có SOS mới, mọi Operator của trạm (và Admin) đều thấy modal "Cần bạn xử lý" (`IncomingIncidentToasts.tsx`).
- Modal chỉ tự tắt khi sự cố hết `pending` (đã duyệt / hủy / chuyển trạm) — memo `incomingIncidents` trong `DispatchContext.tsx` dòng ~1600.
- Operator A bấm "Xác minh ngay" thì modal của Operator B **vẫn còn**, vì web **không gọi API khóa mềm**: `lockIncident` có trong `DispatchContext.tsx` dòng ~1834 nhưng không component nào gọi.

Backend đã có sẵn, không cần đổi:
- `PUT /api/incidents/{id}/lock`: giữ khóa 2 phút, gọi lại mỗi ~60 giây để gia hạn. Người khác đang giữ → 409 kèm tên.
- `DELETE /api/incidents/{id}/lock`: nhả khóa khi đóng.
- Mỗi lần khóa / nhả, SignalR gửi `ReceiveIncidentLock` `{ incidentId, lockedByOperatorId, lockedByOperatorName, lockExpiresAt }` tới Operator của trạm phụ trách + Admin. Web đã nghe sự kiện này (`setIncidentLock`, dòng ~1098) và đã map vào `incident.lock`.

Việc cần làm (web):
1. Gọi `lockIncident(id)` khi Operator bấm "Xác minh ngay" trên modal và khi mở chi tiết ca trong Hàng đợi (`IncidentDetailDrawer`). Gia hạn mỗi 60 giây khi còn mở; gọi `DELETE .../lock` khi đóng drawer, duyệt xong hoặc rời trang.
2. Nếu khóa trả 409: không mở chế độ thẩm định, báo "Ca đang được {tên} xử lý" (key `context.lockedByOther`).
3. Trong memo `incomingIncidents` (hoặc ngay trong `IncomingIncidentToasts`), bỏ các ca có `incident.lock` còn hạn và `lock.operatorId !== user.id`. Khi nhận `ReceiveIncidentLock` của người khác, modal ở máy kia sẽ tự tắt; ca vẫn nằm trong Hàng đợi với nhãn "đang được X xử lý" (`IncidentRow` đã có hiển thị khóa).
4. Khóa hết hạn hoặc bị nhả mà ca vẫn `pending` thì không cần hiện lại modal; ca vẫn còn trong Hàng đợi.

Kiểm thử: mở hai trình duyệt bằng hai Operator cùng trạm, gửi một SOS. Cả hai thấy modal. A bấm "Xác minh ngay" thì modal của B tắt trong khoảng 1 giây, và dòng ca ở Hàng đợi của B hiện tên A. A đóng chi tiết thì B mở được ca.
