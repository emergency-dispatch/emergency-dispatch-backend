import os
import re
import sys
import time
import json
import io
import torch
import torch.nn as nn
from typing import Optional, List
from contextlib import asynccontextmanager
import hmac
from fastapi import FastAPI, UploadFile, File, Form, HTTPException, Header, Depends
from fastapi.middleware.cors import CORSMiddleware
from pydantic import BaseModel
from PIL import Image
from transformers import Qwen2_5_VLForConditionalGeneration, AutoProcessor
from bitsandbytes.nn.modules import Linear4bit
from peft import PeftModel
import peft.tuners.lora.bnb as peft_bnb
from qwen_vl_utils import process_vision_info

@asynccontextmanager
async def lifespan(_app: FastAPI):
    # Khởi động và nạp mô hình vào GPU khi server bật
    load_ai_model()
    yield

# Khởi tạo FastAPI App
app = FastAPI(
    title="SEP490 Emergency Dispatch AI Service",
    description="Microservice phân tích sự cố khẩn cấp sử dụng Qwen2.5-VL-3B LoRA Adapter (Local GPU)",
    version="1.0.0",
    lifespan=lifespan
)

app.add_middleware(
    CORSMiddleware,
    allow_origins=["*"],
    allow_credentials=True,
    allow_methods=["*"],
    allow_headers=["*"],
)

# Phiên bản service: notebook Kaggle và /health in ra để biết đang chạy bản nào.
# Bản cũ không có trường này (cũng không có confidence_source) → độ tin cậy luôn 0.95 / 0.85
SERVICE_VERSION = "2026-11-29"

# Cấu hình đường dẫn model
BASE_MODEL_ID = "unsloth/Qwen2.5-VL-3B-Instruct-unsloth-bnb-4bit"
LORA_ADAPTER_DIR = os.path.abspath(os.environ.get(
    "AI_LORA_ADAPTER_DIR", os.path.join(os.path.dirname(__file__), "lora_adapter")))
DEVICE = "cuda:0" if torch.cuda.is_available() else "cpu"

# Cấu hình khi đưa service ra Internet (Kaggle + ngrok). Mặc định giữ nguyên hành vi chạy local.
#   AI_SERVICE_API_KEY   : bắt buộc header X-AI-Service-Key đúng khóa này (trống = không kiểm tra)
#   AI_MAX_IMAGE_SIDE    : cạnh ảnh tối đa (384 cho GPU 4GB; 512 giống lúc đánh giá nếu GPU đủ lớn)
#   AI_ALLOW_LOCAL_PATHS : "1" cho phép image_url là đường dẫn file trên máy; tắt khi public
API_KEY = os.environ.get("AI_SERVICE_API_KEY", "").strip()
MAX_IMAGE_SIDE = int(os.environ.get("AI_MAX_IMAGE_SIDE", "384"))
ALLOW_LOCAL_PATHS = os.environ.get("AI_ALLOW_LOCAL_PATHS", "1") == "1"
#   AI_TRANSLATE         : "1" (mặc định) dịch mô tả sang ngôn ngữ còn thiếu bằng model gốc (tắt LoRA); "0" = tắt
TRANSLATE_ENABLED = os.environ.get("AI_TRANSLATE", "1") == "1"


def localized_message(vi: str, en: str, language) -> str:
    if isinstance(language, str):
        for item in language.split(","):
            code = item.strip().split(";")[0].lower().split("-")[0]
            if code in ("vi", "en"):
                return en if code == "en" else vi
    return vi


def require_api_key(x_ai_service_key: Optional[str] = Header(None), accept_language: str = Header("vi", alias="Accept-Language")):
    if API_KEY and not hmac.compare_digest(x_ai_service_key or "", API_KEY):
        raise HTTPException(status_code=401, detail=localized_message("Sai hoặc thiếu X-AI-Service-Key.", "Invalid or missing X-AI-Service-Key.", accept_language))

TRAIN_PROMPT = (
    "Phân tích ảnh hiện trường cho hệ thống điều phối khẩn cấp SEP490. "
    "Trả về DUY NHẤT JSON: {\"incident_type\": \"fire|accident|none\", \"severity_level\": 0-3, "
    "\"traffic_jam\": true|false, \"tags\": [\"...\"], \"description\": \"1-2 câu tiếng Việt\"}"
)

# Biến toàn cục lưu model và processor
model = None
processor = None
is_model_ready = False

def replace_unquantized_linear4bit(target_model):
    """
    Chuyển đổi các layer Linear4bit chưa nén 4-bit (giữ ma trận 2D FP16)
    sang nn.Linear chuẩn để tránh lỗi assert bitsandbytes trên Windows.
    """
    converted = 0
    for name, mod in list(target_model.named_modules()):
        if isinstance(mod, Linear4bit) and hasattr(mod.weight, "shape"):
            if len(mod.weight.shape) == 2 and mod.weight.shape[1] != 1:
                parts = name.split(".")
                parent = target_model
                for p in parts[:-1]:
                    parent = getattr(parent, p)
                attr_name = parts[-1]
                
                has_bias = mod.bias is not None
                linear = nn.Linear(
                    mod.in_features,
                    mod.out_features,
                    bias=has_bias,
                    device=mod.weight.device,
                    dtype=mod.weight.dtype
                )
                linear.weight.data.copy_(mod.weight.data)
                if has_bias:
                    linear.bias.data.copy_(mod.bias.data)
                setattr(parent, attr_name, linear)
                converted += 1
    return converted

def safe_patch_peft():
    """Vá tương thích giữa bitsandbytes 4-bit của Unsloth và thư viện PEFT"""
    orig_dispatch = peft_bnb.dispatch_bnb_4bit
    def safe_dispatch_bnb_4bit(target, adapter_name, config, **kwargs):
        if hasattr(target, "weight"):
            if not hasattr(target.weight, "compress_statistics"):
                target.weight.compress_statistics = False
            if not hasattr(target.weight, "quant_type"):
                target.weight.quant_type = "nf4"
        return orig_dispatch(target, adapter_name, config, **kwargs)
    peft_bnb.dispatch_bnb_4bit = safe_dispatch_bnb_4bit

if sys.platform == "win32":
    try:
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
        sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

def load_ai_model():
    global model, processor, is_model_ready
    print(f"[AI Service] Dang nap Processor tu: {LORA_ADAPTER_DIR}")
    processor = AutoProcessor.from_pretrained(LORA_ADAPTER_DIR)

    print(f"[AI Service] Dang nap Base Model: {BASE_MODEL_ID} (4-bit, Device: {DEVICE})...")
    base_model = Qwen2_5_VLForConditionalGeneration.from_pretrained(
        BASE_MODEL_ID,
        device_map="auto" if DEVICE.startswith("cuda") else None,
        torch_dtype=torch.float16 if DEVICE.startswith("cuda") else torch.float32
    )

    conv_count = replace_unquantized_linear4bit(base_model)
    print(f"[AI Service] Da chuyen doi {conv_count} layer sang nn.Linear chuan.")

    safe_patch_peft()
    print(f"[AI Service] Dang ghep noi LoRA Adapter tu: {LORA_ADAPTER_DIR}...")
    model = PeftModel.from_pretrained(base_model, LORA_ADAPTER_DIR)
    model.eval()
    is_model_ready = True
    print("[AI Service] Model Qwen2.5-VL-3B LoRA da san sang phuc vu suy luan!")

# Pydantic schemas
class AnalyzeResponse(BaseModel):
    is_emergency: bool
    incident_type: str
    severity_level: int
    traffic_jam: bool
    tags: List[str]
    description: str
    description_vi: str = ""
    description_en: str = ""
    description_en_is_fallback: bool = False
    description_vi_is_fallback: bool = False
    # Ngôn ngữ của mô tả được dịch thêm ("vi" / "en"), null = cả hai do model sinh hoặc không dịch được
    description_translated: Optional[str] = None
    confidence: float
    # "logprob" = xác suất token thật (p(loại) × p(mức độ)); "heuristic" = không đo được, backend không dùng để tự điều phối
    confidence_source: str = "heuristic"
    type_probability: Optional[float] = None
    severity_probability: Optional[float] = None
    raw_response: str
    inference_time_ms: int
    model_name: str = "Qwen2.5-VL-3B-LoRA"

@app.get("/health")
def health_check():
    return {
        "status": "healthy" if is_model_ready else "loading",
        "device": DEVICE,
        "cuda_available": torch.cuda.is_available(),
        "gpu_name": torch.cuda.get_device_name(0) if torch.cuda.is_available() else None,
        "lora_adapter": LORA_ADAPTER_DIR,
        "model_ready": is_model_ready,
        "service_version": SERVICE_VERSION,
        "confidence_mode": "logprob",
        "translation": TRANSLATE_ENABLED,
    }

def value_token_probability(output_text: str, token_ids, step_probs, pattern: str) -> Optional[float]:
    """
    Xác suất model gán cho token đầu tiên của giá trị khớp pattern (nhóm 1) trong output_text.
    step_probs[i] = xác suất của token thứ i đã sinh (greedy). Không đổi model, không cần train lại.
    """
    match = re.search(pattern, output_text)
    if not match:
        return None
    char_pos = match.start(1)
    tokenizer = processor.tokenizer
    # Tìm token đầu tiên mà phần văn bản giải mã tới nó vượt qua vị trí ký tự của giá trị
    for k in range(len(token_ids)):
        prefix = tokenizer.decode(token_ids[:k + 1], skip_special_tokens=True, clean_up_tokenization_spaces=False)
        if len(prefix) > char_pos:
            return float(step_probs[k])
    return None


_RESULT_KEYS = ("incident_type", "severity_level", "traffic_jam", "tags", "description", "description_en")


def _decode_json_objects(text: str) -> list:
    """Mọi object JSON nằm liền nhau trong text (bỏ qua ```json, xuống dòng, chữ thừa giữa các object)"""
    decoder = json.JSONDecoder()
    objects = []
    i = text.find("{")
    while i != -1:
        try:
            obj, end = decoder.raw_decode(text, i)
        except ValueError:
            i = text.find("{", i + 1)
            continue
        if isinstance(obj, dict) and any(k in obj for k in _RESULT_KEYS):
            objects.append(obj)
        i = text.find("{", end)
    return objects


def _salvage_fields(text: str) -> Optional[dict]:
    """JSON bị cắt giữa chừng (hết token): vẫn lấy được loại + mức độ nếu 2 trường này đã sinh xong"""
    type_match = re.search(r'"incident_type"\s*:\s*"(fire|accident|none)"', text)
    severity_match = re.search(r'"severity_level"\s*:\s*"?([0-3])\b', text)
    if not type_match or not severity_match:
        return None
    result = {"incident_type": type_match.group(1), "severity_level": int(severity_match.group(1))}
    jam_match = re.search(r'"traffic_jam"\s*:\s*(true|false)', text)
    if jam_match:
        result["traffic_jam"] = jam_match.group(1) == "true"
    tags_match = re.search(r'"tags"\s*:\s*\[([^\]]*)\]', text)
    if tags_match:
        result["tags"] = re.findall(r'"([^"]+)"', tags_match.group(1))
    for key in ("description", "description_en"):
        desc_match = re.search(r'"' + key + r'"\s*:\s*"((?:[^"\\]|\\.)*)"', text)
        if desc_match:
            try:
                result[key] = json.loads('"' + desc_match.group(1) + '"')
            except ValueError:
                result[key] = desc_match.group(1)
    return result


def extract_json(text: str) -> dict:
    """
    Parse kết quả sinh của mô hình. Khoá "_parse" cho biết cách đọc được:
      ok       — đúng 1 object JSON
      merged   — nhiều object liền nhau (VD model viết JSON thứ 2 chỉ chứa description_en vì adapter chưa học
                 trường này): object đầu quyết định loại / mức độ (cũng là chỗ tính xác suất token), object sau
                 chỉ bổ sung trường còn thiếu
      salvaged — JSON bị cắt (hết token) nhưng đã có incident_type + severity_level
      failed   — không đọc được gì
    """
    clean_text = text.strip()
    objects = _decode_json_objects(clean_text)
    if objects:
        result = dict(objects[0])
        for extra in objects[1:]:
            for key, value in extra.items():
                if key not in result or result[key] in (None, "", []):
                    result[key] = value
        result["_parse"] = "ok" if len(objects) == 1 else "merged"
        return result

    salvaged = _salvage_fields(clean_text)
    if salvaged is not None:
        salvaged["_parse"] = "salvaged"
        return salvaged

    return {
        "incident_type": "none",
        "severity_level": 0,
        "traffic_jam": False,
        "tags": ["unparseable"],
        "description": clean_text[:200],
        "_parse": "failed"
    }

# Ký tự chỉ có trong tiếng Việt (nguyên âm có dấu, đ) — dùng để nhận diện ngôn ngữ mô tả model sinh ra
_VI_CHARS = re.compile(r"[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]", re.IGNORECASE)


def is_vietnamese(text: str) -> bool:
    letters = sum(ch.isalpha() for ch in text)
    if letters == 0:
        return False
    return len(_VI_CHARS.findall(text)) / letters >= 0.05


def translate_text(text: str, target: str) -> Optional[str]:
    """
    Dịch mô tả sang target ("vi" / "en") bằng chính Qwen2.5-VL gốc (tắt LoRA: adapter chỉ học sinh JSON phân loại,
    model gốc dịch tốt hơn). Chỉ văn bản, greedy, giới hạn token. Lỗi / kết quả rỗng → None (service dùng câu mặc định)
    """
    if not TRANSLATE_ENABLED or not text.strip():
        return None
    instruction = (
        "Dịch đoạn mô tả hiện trường sự cố sau sang tiếng Việt tự nhiên, chính xác, giữ nguyên sự kiện và mức độ "
        "không chắc chắn, không thêm chi tiết mới. Chỉ trả về bản dịch, không giải thích.\n\n"
        if target == "vi" else
        "Translate the following incident scene description into natural, accurate English. Keep the facts and the "
        "level of uncertainty, add no new details. Return only the translation, no explanation.\n\n"
    )
    messages = [{"role": "user", "content": [{"type": "text", "text": instruction + text.strip()}]}]
    try:
        prompt_text = processor.apply_chat_template(messages, tokenize=False, add_generation_prompt=True)
        inputs = processor(text=[prompt_text], padding=True, return_tensors="pt").to(DEVICE)
        with torch.no_grad(), model.disable_adapter():
            out = model.generate(
                **inputs,
                max_new_tokens=max(32, min(512, int(os.getenv("AI_TRANSLATE_MAX_TOKENS", "256")))),
                do_sample=False
            )
        translated = processor.batch_decode(
            [out[0][inputs.input_ids.shape[1]:]], skip_special_tokens=True, clean_up_tokenization_spaces=False
        )[0].strip()
    except Exception as e:
        print(f"[AI Service] Dịch mô tả sang {target} lỗi: {e}")
        return None
    # Bỏ nhãn / ngoặc model hay thêm, giữ đoạn đầu
    translated = re.sub(r"^(bản dịch|translation)\s*:\s*", "", translated, flags=re.IGNORECASE).strip().strip('"').strip()
    translated = translated.split("\n\n")[0].strip()
    if not translated:
        return None
    # Dịch sai chiều (vẫn cùng ngôn ngữ nguồn) thì coi như không dịch được
    if (target == "vi") != is_vietnamese(translated):
        return None
    return translated


def bilingual_descriptions(description: str, description_en: str, parse_failed: bool):
    """
    Model lúc viết description tiếng Việt, lúc viết tiếng Anh, có khi bỏ description_en. Xếp lại theo ngôn ngữ thật
    rồi dịch phần còn thiếu. Trả về (vi, en, translated_to): vi / en có thể None nếu không có và không dịch được
    """
    if parse_failed:
        # description lúc này là text thô của model, không phải mô tả: không xếp ngôn ngữ, không dịch
        return None, None, None
    vi = en = None
    for text in (description, description_en):
        text = (text or "").strip()
        if not text:
            continue
        if is_vietnamese(text):
            vi = vi or text
        else:
            en = en or text
    translated_to = None
    if vi and not en:
        en = translate_text(vi, "en")
        translated_to = "en" if en else None
    elif en and not vi:
        vi = translate_text(en, "vi")
        translated_to = "vi" if vi else None
    return vi, en, translated_to

@app.post("/api/analyze-incident", response_model=AnalyzeResponse, dependencies=[Depends(require_api_key)])
async def analyze_incident(
    image: Optional[UploadFile] = File(None),
    image_url: Optional[str] = Form(None),
    citizen_note: Optional[str] = Form(None),
    accept_language: str = Header("vi", alias="Accept-Language")
):
    """
    Phân tích ảnh hiện trường và bối cảnh sự cố bằng mô hình Qwen2.5-VL LoRA
    """
    if not is_model_ready:
        raise HTTPException(status_code=503, detail=localized_message("Mô hình AI đang khởi động, vui lòng thử lại sau giây lát.", "The AI model is starting. Please try again shortly.", accept_language))

    start_time = time.time()
    pil_image = None

    try:
        if image is not None:
            contents = await image.read()
            pil_image = Image.open(io.BytesIO(contents)).convert("RGB")
        elif image_url:
            clean_url = image_url.strip().strip('"').strip("'")
            if ALLOW_LOCAL_PATHS and os.path.exists(clean_url):
                pil_image = Image.open(clean_url).convert("RGB")
            elif not clean_url.lower().startswith(("http://", "https://")):
                raise HTTPException(status_code=400, detail=localized_message("image_url phải là URL http(s).", "image_url must be an http(s) URL.", accept_language))
            else:
                import urllib.request
                req = urllib.request.Request(clean_url, headers={"User-Agent": "Mozilla/5.0"})
                with urllib.request.urlopen(req) as resp:
                    data = resp.read()
                    pil_image = Image.open(io.BytesIO(data)).convert("RGB")
        else:
            raise HTTPException(status_code=400, detail=localized_message("Cần cung cấp file ảnh (image) hoặc đường link ảnh (image_url).", "Provide an image file (image) or an image URL (image_url).", accept_language))
    except HTTPException:
        raise
    except Exception as e:
        raise HTTPException(status_code=400, detail=localized_message(f"Không đọc được hình ảnh: {e}", f"Failed to read image: {e}", accept_language))

    max_side = MAX_IMAGE_SIDE
    if max(pil_image.size) > max_side:
        pil_image.thumbnail((max_side, max_side), Image.Resampling.LANCZOS)

    prompt = TRAIN_PROMPT + (
        " Giữ description bằng tiếng Việt. Bổ sung description_en là bản dịch tiếng Anh của description, "
        "giữ nguyên sự kiện và mức độ không chắc chắn, không bổ sung chi tiết mới."
    )
    if citizen_note:
        prompt += f" Bối cảnh người dân báo: {citizen_note}"

    messages = [
        {
            "role": "user",
            "content": [
                {"type": "image", "image": pil_image},
                {"type": "text", "text": prompt}
            ]
        }
    ]

    try:
        text_input = processor.apply_chat_template(messages, tokenize=False, add_generation_prompt=True)
        # Tùy phiên bản qwen_vl_utils trả 2 hoặc 3 giá trị (thêm video_kwargs) → chỉ lấy 2 phần đầu
        vision_info = process_vision_info(messages)
        image_inputs, video_inputs = vision_info[0], vision_info[1]
        inputs = processor(
            text=[text_input],
            images=image_inputs,
            videos=video_inputs,
            padding=True,
            return_tensors="pt"
        )
        inputs = inputs.to(DEVICE)

        with torch.no_grad():
            generation = model.generate(
                **inputs,
                # 512: câu trả lời có cả description tiếng Việt và description_en (đôi khi trong 2 object JSON)
                max_new_tokens=max(64, min(1024, int(os.getenv("AI_MAX_NEW_TOKENS", "512")))),
                do_sample=False,
                output_scores=True,
                return_dict_in_generate=True
            )
        generated_ids = generation.sequences

        generated_ids_trimmed = [
            out_ids[len(in_ids):] for in_ids, out_ids in zip(inputs.input_ids, generated_ids)
        ]
        # Xác suất (softmax) của từng token đã sinh — greedy nên token chọn là token có xác suất cao nhất ở bước đó
        new_token_ids = generated_ids_trimmed[0].tolist()
        step_probs = []
        for step, scores in enumerate(generation.scores):
            if step >= len(new_token_ids):
                break
            step_probs.append(torch.softmax(scores[0].float(), dim=-1)[new_token_ids[step]].item())
        output_text = processor.batch_decode(
            generated_ids_trimmed,
            skip_special_tokens=True,
            clean_up_tokenization_spaces=False
        )[0]

        inference_time_ms = int((time.time() - start_time) * 1000)
        parsed = extract_json(output_text)
        parse_status = parsed.pop("_parse", "ok")
        if parse_status != "ok":
            print(f"[AI Service] JSON {parse_status}: {output_text[:300]!r}")

        incident_type = str(parsed.get("incident_type", "none")).lower()
        if incident_type not in ("fire", "accident", "none"):
            incident_type = "none"
        try:
            severity_level = min(3, max(0, int(parsed.get("severity_level", 0))))
        except (TypeError, ValueError):
            severity_level = 0
        raw_jam = parsed.get("traffic_jam", False)
        traffic_jam = raw_jam.strip().lower() == "true" if isinstance(raw_jam, str) else bool(raw_jam)
        tags = parsed.get("tags", [])
        if not isinstance(tags, list):
            tags = [str(tags)]
        raw_description_en = parsed.get("description_en")
        description_vi, description_en, description_translated = bilingual_descriptions(
            str(parsed.get("description", "")),
            raw_description_en if isinstance(raw_description_en, str) else "",
            parse_status == "failed")
        description_vi_is_fallback = not description_vi
        if description_vi_is_fallback:
            # Không đọc được JSON: giữ đoạn text thô như trước để Operator xem; còn lại dùng câu mặc định
            description_vi = (str(parsed.get("description", "")) if parse_status == "failed" else "") or (
                f"Chưa có mô tả tiếng Việt. Loại sự cố: {incident_type}; mức độ: {severity_level}. Cần Operator xem xét.")
        description_en_is_fallback = not description_en
        if description_en_is_fallback:
            description_en = f"A detailed English description is unavailable. Incident: {incident_type}; severity: {severity_level}. Operator review may be required."

        is_emergency = incident_type in ["fire", "accident"] and severity_level > 0

        # Độ tin cậy thật: p(token loại sự cố) × p(token mức độ). Không tìm được vị trí → heuristic cũ, backend không tự điều phối
        type_probability = value_token_probability(output_text, new_token_ids, step_probs, r'"incident_type"\s*:\s*"([^"]+)"')
        severity_probability = value_token_probability(output_text, new_token_ids, step_probs, r'"severity_level"\s*:\s*"?(\d)')
        if parse_status == "failed":
            # Không đọc được kết quả → không báo độ tin cậy (trước đây vẫn gửi 0.99 của token gốc, Operator thấy "AI 99%"
            # cạnh "Chưa phân loại")
            confidence = 0.0
            confidence_source = "unparseable"
        elif type_probability is not None and severity_probability is not None:
            confidence = round(type_probability * severity_probability, 4)
            confidence_source = "logprob"
        else:
            confidence = 0.95 if is_emergency else 0.85
            confidence_source = "heuristic"

        return AnalyzeResponse(
            is_emergency=is_emergency,
            incident_type=incident_type,
            severity_level=severity_level,
            traffic_jam=traffic_jam,
            tags=tags,
            description=localized_message(description_vi, description_en, accept_language),
            description_vi=description_vi,
            description_en=description_en,
            description_en_is_fallback=description_en_is_fallback,
            description_vi_is_fallback=description_vi_is_fallback,
            description_translated=description_translated,
            confidence=confidence,
            confidence_source=confidence_source,
            type_probability=type_probability,
            severity_probability=severity_probability,
            raw_response=output_text,
            inference_time_ms=inference_time_ms,
            model_name="Qwen2.5-VL-3B-LoRA"
        )

    except HTTPException:
        raise
    except Exception as e:
        raise HTTPException(status_code=500, detail=localized_message(f"Lỗi suy luận AI: {e}", f"AI inference failed: {e}", accept_language))
    finally:
        if torch.cuda.is_available():
            torch.cuda.empty_cache()

if __name__ == "__main__":
    import uvicorn
    # Chạy uvicorn trực tiếp với đối tượng app
    uvicorn.run(app, host="0.0.0.0", port=8000)
