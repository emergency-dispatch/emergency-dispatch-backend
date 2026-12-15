# AI service — TriageVL-3B

Microservice FastAPI phục vụ mô hình **TriageVL-3B**: Qwen2.5-VL-3B (4-bit) kèm adapter LoRA của nhóm.
Backend gọi `POST /api/analyze-incident` qua cấu hình `AiService:LocalServiceUrl`. Nếu service lỗi hoặc quá thời gian chờ, backend chuyển sang OpenRouter, rồi tới trạng thái Unclassified.

```
ai-service/
├── ai_service.py          # FastAPI service
├── requirements.txt       # phiên bản thư viện đã chạy được
├── run_ai_service.bat     # chạy local trên Windows (port 8000)
├── kaggle_serve_ngrok.py  # chạy trên Kaggle + ngrok (dán vào 1 cell)
└── lora_adapter/          # KHÔNG có trong git (~127 MB) — tự chép vào đây
```

## Adapter

`lora_adapter/` (gồm `adapter_model.safetensors`, `adapter_config.json`, tokenizer…) không đưa lên git vì quá lớn.
Bản gốc nằm ở `D:\SEP490\TrainAI\lora_adapter`. Chép cả thư mục vào `ai-service/lora_adapter/`, hoặc đặt biến môi trường `AI_LORA_ADAPTER_DIR` trỏ tới nơi khác.

## Chạy local (GPU ≥ 4 GB)

```bash
pip install torch --index-url https://download.pytorch.org/whl/cu126
pip install -r requirements.txt
run_ai_service.bat            # hoặc: python ai_service.py
```

Kiểm tra: `GET http://127.0.0.1:8000/health` → `"model_ready": true`. Backend để `AiService:ApiKey` trống.

## Chạy trên Kaggle (ngrok)

Làm theo hướng dẫn ở đầu `kaggle_serve_ngrok.py`. Notebook in ra sẵn đoạn `AiService` để dán vào `appsettings.json` của backend.

## Biến môi trường

| Biến | Mặc định | Ý nghĩa |
|---|---|---|
| `AI_LORA_ADAPTER_DIR` | `./lora_adapter` | Thư mục adapter |
| `AI_SERVICE_API_KEY` | trống (không kiểm tra) | Bắt buộc header `X-AI-Service-Key` đúng khóa. **Phải đặt khi public** |
| `AI_MAX_IMAGE_SIDE` | `384` | Cạnh ảnh tối đa. 384 cho GPU 4 GB; 512 giống lúc đánh giá |
| `AI_ALLOW_LOCAL_PATHS` | `1` | Cho phép `image_url` là đường dẫn file trên máy. **Đặt `0` khi public** |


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
