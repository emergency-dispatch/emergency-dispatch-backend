"""Relative scores over fire/accident/none from complete label-sequence likelihoods.
These closed-set scores are not calibrated incident probabilities or dispatch confidence.
"""
import math
import torch

PROBABILITY_SOURCE = "logprob-label-sequence"
INCIDENT_TYPES = ("fire", "accident", "none")
_TYPE_PREFIX = '{"incident_type": "'


def _extend_inputs(inputs, suffix):
    ids = inputs["input_ids"]
    if ids.ndim != 2 or ids.shape[0] != 1 or ids.shape[1] == 0:
        raise ValueError("Class scoring requires one non-empty input sequence")
    suffix_tensor = torch.tensor([suffix], dtype=ids.dtype, device=ids.device)
    stale = {"input_ids", "attention_mask", "position_ids", "cache_position", "past_key_values",
             "inputs_embeds", "labels", "token_type_ids", "mm_token_type_ids", "logits_to_keep",
             "use_cache", "return_dict"}
    extended = {key: value for key, value in inputs.items() if key not in stale}
    extended["input_ids"] = torch.cat((ids, suffix_tensor), dim=1)
    for key, fill in (("attention_mask", 1), ("token_type_ids", 0), ("mm_token_type_ids", 0)):
        if key not in inputs:
            continue
        original = inputs[key]
        if original.shape != ids.shape:
            raise ValueError(f"Unsupported shape for {key}")
        extra = torch.full((1, len(suffix)), fill, dtype=original.dtype, device=original.device)
        extended[key] = torch.cat((original, extra), dim=1)
    return extended


def score_incident_type_probabilities(model, tokenizer, inputs):
    """Score three full labels serially, with the original image/prompt and active LoRA.

    Tokenize the entire JSON suffix including its closing quote, handling labels
    split across tokens and BPE boundary merges. Sum token log-likelihoods and
    normalize over all alternatives, without length averaging or new generation.
    """
    suffixes = [list(tokenizer.encode(_TYPE_PREFIX + label + '"', add_special_tokens=False))
                for label in INCIDENT_TYPES]
    if any(not ids for ids in suffixes) or len({tuple(ids) for ids in suffixes}) != 3:
        raise ValueError("Tokenizer cannot distinguish all incident labels")
    common = 0
    for tokens in zip(*suffixes):
        if len(set(tokens)) != 1:
            break
        common += 1
    if common == 0 or any(common >= len(ids) for ids in suffixes):
        raise ValueError("No shared JSON prefix for class scoring")
    log_scores = []
    with torch.inference_mode():
        for suffix in suffixes:
            target = suffix[common:]
            candidate = _extend_inputs(inputs, suffix)
            # Qwen2.5-VL / Transformers 5.19: avoid prompt-length x vocabulary logits.
            output = model(**candidate, use_cache=False, return_dict=True,
                           logits_to_keep=len(target) + 1)
            logits = output.logits
            if logits.ndim != 3 or logits.shape[0] != 1 or logits.shape[1] < len(target) + 1:
                raise ValueError("Model returned insufficient class-scoring logits")
            # Logits at t-1 predict the token at t; include the closing quote.
            label_logits = logits[0, -(len(target) + 1):-1, :].float()
            target_ids = torch.tensor(target, dtype=torch.long, device=label_logits.device)
            values = torch.log_softmax(label_logits, dim=-1).gather(1, target_ids[:, None]).squeeze(1)
            score = float(values.double().sum().item())
            if math.isnan(score) or score == math.inf:
                raise ValueError("Model returned non-finite class scores")
            log_scores.append(score)
            del output, logits, label_logits, values, target_ids, candidate
    maximum = max(log_scores)
    if not math.isfinite(maximum):
        raise ValueError("All incident labels have zero likelihood")
    weights = [math.exp(value - maximum) for value in log_scores]
    total = sum(weights)
    return {label: weight / total for label, weight in zip(INCIDENT_TYPES, weights)}
