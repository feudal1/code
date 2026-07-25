import json
import math
import os
import sys
import unicodedata
import urllib.request


def normalize(text: str) -> str:
    """对齐 C# NormalizeEmbeddingText：去掉数字、ASCII 字母、标点及符号。"""
    def keep(c: str) -> bool:
        if c.isspace():
            return True
        if c.isdigit() or ('A' <= c <= 'Z') or ('a' <= c <= 'z'):
            return False
        cat = unicodedata.category(c)
        # P* = punctuation, S* = symbol
        if cat.startswith('P') or cat.startswith('S'):
            return False
        return True

    return ''.join(c for c in text if keep(c)).strip()


def embed(text: str):
    host = (os.environ.get('OLLAMA_HOST') or 'http://127.0.0.1:11434').rstrip('/')
    if not host.startswith('http'):
        host = 'http://' + host
    model = os.environ.get('OLLAMA_EMBED_MODEL') or 'nomic-embed-text'
    payload = json.dumps({'model': model, 'input': text}).encode('utf-8')
    req = urllib.request.Request(
        f'{host}/api/embed',
        data=payload,
        headers={'Content-Type': 'application/json'},
        method='POST')
    with urllib.request.urlopen(req, timeout=60) as resp:
        data = json.loads(resp.read().decode('utf-8'))
    if 'embeddings' in data and data['embeddings']:
        return data['embeddings'][0]
    if 'embedding' in data:
        return data['embedding']
    raise ValueError(f'无法解析 embedding 响应: {data.keys()}')


def cosine(a, b):
    n = min(len(a), len(b))
    if n == 0:
        return 0.0
    dot = sum(a[i] * b[i] for i in range(n))
    norm_a = math.sqrt(sum(x * x for x in a))
    norm_b = math.sqrt(sum(x * x for x in b))
    if norm_a == 0 or norm_b == 0:
        return 0.0
    return dot / (norm_a * norm_b)


if __name__ == '__main__':
    text1 = sys.argv[1] if len(sys.argv) > 1 else '1400动力前后支撑h750'
    text2 = sys.argv[2] if len(sys.argv) > 2 else '动力1000x750前后支撑'
    n1 = normalize(text1)
    n2 = normalize(text2)
    print(f'text1: {text1}')
    print(f'text2: {text2}')
    print(f'normalized1: {n1}')
    print(f'normalized2: {n2}')
    try:
        v1 = embed(n1)
        v2 = embed(n2)
        print(f'dimension: {len(v1)}')
        print(f'score: {cosine(v1, v2):.4f}')
    except Exception as e:
        print(f'error: {e}')
