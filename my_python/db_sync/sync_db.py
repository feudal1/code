"""
数据库同步工具 (HTTP API 代理版)
通过 InfinityFree PHP API 代理访问 MySQL，绕过外部 IP 连接限制。

用法:
  python sync_db.py push           # 本地 SQLite → 远程 MySQL（上传）
  python sync_db.py pull           # 远程 MySQL → 本地 SQLite（下载，每日 17:30）
  python sync_db.py test           # 测试 API 连接
  python sync_db.py test-local     # 列出本地 SQLite 库表状态
"""

import os
import re
import sys
import time
import json
import sqlite3
import hashlib
import logging
from datetime import datetime
from typing import Any, Dict, List, Optional, Tuple

import requests
from Crypto.Cipher import AES

from config import (
    API_BASE_URL, API_AUTH_TOKEN,
    LOCAL_DATA_DIR, DATABASES, LOG_DIR, LOG_RETENTION_DAYS,
)

# 修复 Windows 控制台编码
if sys.platform == "win32":
    try:
        sys.stdout.reconfigure(encoding="utf-8")
        sys.stderr.reconfigure(encoding="utf-8")
    except Exception:
        pass


def setup_logging(name: str = "db_sync") -> logging.Logger:
    os.makedirs(LOG_DIR, exist_ok=True)
    log_file = os.path.join(LOG_DIR, f"{name}_{datetime.now():%Y%m%d}.log")
    logger = logging.getLogger(name)
    logger.setLevel(logging.DEBUG)
    if logger.handlers:
        return logger
    fmt = logging.Formatter(
        "%(asctime)s | %(levelname)-7s | %(message)s", datefmt="%Y-%m-%d %H:%M:%S"
    )
    fh = logging.FileHandler(log_file, encoding="utf-8")
    fh.setLevel(logging.DEBUG)
    fh.setFormatter(fmt)
    logger.addHandler(fh)
    ch = logging.StreamHandler(sys.stdout)
    ch.setLevel(logging.INFO)
    ch.setFormatter(fmt)
    logger.addHandler(ch)
    return logger


log = setup_logging()

# requests 会话（复用连接 + 自动处理 InfinityFree JS 挑战）
session = requests.Session()
session.headers.update({
    "User-Agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Safari/537.36",
    "Accept": "application/json, text/html, */*",
    "Accept-Language": "en-US,en;q=0.9",
    "X-Auth-Token": API_AUTH_TOKEN,
})


# ============================================================
# InfinityFree JS 挑战自动解决
# ============================================================
_CHALLENGE_RE = re.compile(
    r'toNumbers\("([a-f0-9]+)"\).*?'
    r'toNumbers\("([a-f0-9]+)"\).*?'
    r'toNumbers\("([a-f0-9]+)"\)',
    re.DOTALL
)


def solve_infinityfree_challenge(html: str) -> Optional[str]:
    """解析 InfinityFree aes.js 挑战页面，返回 __test cookie 值"""
    m = _CHALLENGE_RE.search(html)
    if not m:
        return None

    a_hex, b_hex, c_hex = m.group(1), m.group(2), m.group(3)
    try:
        key = bytes.fromhex(a_hex)
        iv = bytes.fromhex(b_hex)
        data = bytes.fromhex(c_hex)

        # AES-256-CBC 解密 (InfinityFree 使用 16 字节 key 作为 256-bit key 的前 16 字节，
        # 但实际 AES-128-CBC 更常见，先试 AES-128)
        cipher = AES.new(key, AES.MODE_CBC, iv=iv)
        decrypted = cipher.decrypt(data)

        # 去除 PKCS7 填充
        pad_len = decrypted[-1]
        if 0 < pad_len <= 16:
            decrypted = decrypted[:-pad_len]

        return decrypted.hex()
    except Exception as e:
        log.debug("JS 挑战解密失败: %s", e)
        return None


# ============================================================
# API 调用
# ============================================================
def api_call(action: str, **kwargs) -> dict:
    """调用 PHP API 代理（自动处理 JS 挑战）"""
    payload = {"action": action, **kwargs}
    headers = {"Content-Type": "application/json; charset=utf-8"}

    for retry in range(3):
        try:
            resp = session.post(API_BASE_URL, json=payload, timeout=300, headers=headers)
            resp.raise_for_status()

            # 检查是否被 JS 挑战拦截
            if 'aes.js' in resp.text or 'toNumbers' in resp.text:
                if retry < 2:
                    cookie_val = solve_infinityfree_challenge(resp.text)
                    if cookie_val:
                        session.cookies.set("__test", cookie_val, domain=".ifree.page")
                        log.debug("已解决 JS 挑战 (retry %d)", retry + 1)
                        continue
                return {"error": "无法绕过 JS 挑战"}

            # 解析 JSON
            if not resp.text.strip():
                return {}
            data = resp.json()
            if "error" in data:
                log.error("API 错误: %s", data["error"])
            return data

        except requests.exceptions.Timeout:
            if retry < 2:
                log.warning("请求超时，重试 %d/3...", retry + 2)
                time.sleep(2)
                continue
            return {"error": "请求超时（已重试 3 次）"}
        except requests.exceptions.RequestException as e:
            return {"error": str(e)}
        except json.JSONDecodeError as e:
            log.error("JSON 解析失败: %s", e)
            log.debug("原始响应: %s", resp.text[:200] if 'resp' in dir() else 'N/A')
            return {"error": f"JSON 解析失败: {e}"}

    return {"error": "超过最大重试次数"}


def test_api() -> bool:
    """测试 API 连接"""
    log.info("测试 API 连接: %s", API_BASE_URL)
    data = api_call("ping")
    if data.get("ok"):
        log.info("API 连接成功 — MySQL 版本: %s", data.get("version", "?"))
        tables = api_call("list_tables").get("tables", [])
        log.info("已有 %d 张表", len(tables))
        return True
    else:
        log.error("API 连接失败: %s", data.get("error", "未知错误"))
        return False


# ============================================================
# 本地
# ============================================================
def test_local() -> None:
    """列出本地 SQLite 数据库表状态"""
    log.info("=" * 60)
    log.info("本地 SQLite 数据库状态")
    log.info("=" * 60)
    for db_cfg in DATABASES:
        db_path = os.path.join(LOCAL_DATA_DIR, db_cfg["file"])
        exists = os.path.exists(db_path)
        size = os.path.getsize(db_path) if exists else 0
        size_mb = size / (1024 * 1024)
        status = "OK" if exists else "MISSING"
        log.info("  %-40s %s  %8.2f MB", db_cfg["file"], status, size_mb)


def chunks(lst: list, n: int):
    for i in range(0, len(lst), n):
        yield lst[i:i + n]


# ============================================================
# 从 SQL 文件加载建表语句
# ============================================================
def load_create_table_sqls() -> Dict[str, str]:
    """从 create_mysql_tables.sql 解析所有 CREATE TABLE 语句，返回 {表名: SQL}"""
    sql_path = os.path.join(os.path.dirname(__file__), "create_mysql_tables.sql")
    if not os.path.exists(sql_path):
        log.warning("建表 SQL 文件不存在: %s", sql_path)
        return {}

    with open(sql_path, "r", encoding="utf-8") as f:
        content = f.read()

    # 按 CREATE TABLE 分割
    tables = {}
    # 找到所有 CREATE TABLE IF NOT EXISTS [table_name] (...)
    pattern = re.compile(
        r"CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+`?(\w+)`?\s*\(.*?\)\s*ENGINE=\w+[^;]*;",
        re.DOTALL | re.IGNORECASE
    )
    for m in pattern.finditer(content):
        tables[m.group(1)] = m.group(0)

    return tables


# 缓存加载的建表语句
_TABLE_DDL: Dict[str, str] = {}


def ensure_remote_tables(existing_tables: List[str]) -> int:
    """确保所有需要的远程表已创建，返回新创建的表数"""
    global _TABLE_DDL
    if not _TABLE_DDL:
        _TABLE_DDL = load_create_table_sqls()

    created = 0
    for db_cfg in DATABASES:
        for table_name in db_cfg["tables"]:
            api_table = f"{db_cfg['name']}__{table_name}"
            if api_table in existing_tables:
                continue
            ddl = _TABLE_DDL.get(api_table)
            if not ddl:
                log.warning("找不到 %s 的建表语句", api_table)
                continue
            result = api_call("exec_ddl", sql=ddl)
            if "ddl_ok" in result:
                log.info("  创建表: %s", api_table)
                created += 1
                existing_tables.append(api_table)
            else:
                log.error("  建表失败 %s: %s", api_table, result.get("error", "?"))
    return created


# ============================================================
# PUSH: 本地 SQLite → 远程 MySQL
# ============================================================
def push_all() -> None:
    """将所有本地数据推送到远程 MySQL"""
    log.info("=" * 60)
    log.info("开始推送: 本地 SQLite -> 远程 MySQL")
    log.info("=" * 60)

    # 确保所有表已创建
    existing = api_call("list_tables").get("tables", [])
    log.info("远程已有 %d 张表", len(existing))
    created = ensure_remote_tables(existing)
    if created:
        log.info("新建了 %d 张表", created)

    total_rows = 0

    for db_cfg in DATABASES:
        db_path = os.path.join(LOCAL_DATA_DIR, db_cfg["file"])
        if not os.path.exists(db_path):
            log.warning("跳过 %s (文件不存在)", db_cfg["file"])
            continue

        log.info("--- %s ---", db_cfg["file"])

        for table_name in db_cfg["tables"]:
            api_table = f"{db_cfg['name']}__{table_name}"
            count = push_table(db_path, table_name, api_table)
            total_rows += count

    log.info("=" * 60)
    log.info("推送完成, 共 %d 行", total_rows)
    log.info("=" * 60)


def push_table(db_path: str, sqlite_table: str, api_table: str) -> int:
    """推送单表: SQLite -> API -> MySQL"""
    sqlite_conn = sqlite3.connect(db_path)
    sqlite_conn.row_factory = sqlite3.Row

    try:
        cur = sqlite_conn.cursor()
        cur.execute(f"SELECT * FROM '{sqlite_table}'")
        rows = cur.fetchall()
        columns = [desc[0] for desc in cur.description]

        if not rows:
            log.info("  %-50s | 空表, 跳过", api_table)
            return 0

        log.info("  %-50s | %d 列 x %d 行...", api_table, len(columns), len(rows))

        # 1. 清空远程表
        del_result = api_call("delete_all", table=api_table)
        if "error" in del_result:
            log.error("    清空失败: %s", del_result["error"])
            return 0

        # 2. 计算动态批次大小（基于首行数据大小，控制每次请求 < 1MB）
        sample_rows = rows[:5]
        sample_json = []
        for row in sample_rows:
            row_dict = {}
            for col in columns:
                val = row[col]
                if isinstance(val, bytes):
                    val = val.hex()
                row_dict[col] = val
            sample_json.append(row_dict)
        avg_row_bytes = len(json.dumps(sample_json, ensure_ascii=False)) / len(sample_json)
        # 目标每批 ~512KB
        batch_size = max(1, min(200, int(512 * 1024 / max(avg_row_bytes, 1))))
        log.debug("    批次大小: %d (平均行 %d 字节)", batch_size, int(avg_row_bytes))

        total = 0
        for batch in chunks(rows, batch_size):
            batch_data = []
            for row in batch:
                row_dict = {}
                for col in columns:
                    val = row[col]
                    # 特殊处理: bytes 转 hex 字符串
                    if isinstance(val, bytes):
                        val = val.hex()
                    row_dict[col] = val
                batch_data.append(row_dict)

            # 尝试插入，失败时逐行重试
            ins_result = api_call("insert_batch", table=api_table, columns=columns, rows=batch_data)
            if "error" in ins_result:
                # 逐行重试
                log.debug("    批量插入失败，逐行重试...")
                saved = 0
                for single_row in batch_data:
                    for _ in range(3):
                        r = api_call("insert_batch", table=api_table, columns=columns, rows=[single_row])
                        if "inserted" in r:
                            saved += r["inserted"]
                            break
                        import time
                        time.sleep(0.5)
                total += saved
                if saved < len(batch_data):
                    log.warning("    部分行失败: %d/%d", saved, len(batch_data))
            else:
                total += ins_result.get("inserted", len(batch_data))

            if total % 500 == 0 and total > 0:
                log.info("    已推送 %d / %d ...", total, len(rows))

        log.info("    OK 推送 %d 行", total)
        return total

    except Exception as e:
        log.error("    推送失败: %s", e)
        return 0
    finally:
        sqlite_conn.close()


# ============================================================
# PULL: 远程 MySQL -> 本地 SQLite
# ============================================================
def pull_all() -> None:
    """从远程 MySQL 拉取数据到本地 SQLite"""
    log.info("=" * 60)
    log.info("开始拉取: 远程 MySQL -> 本地 SQLite")
    log.info("=" * 60)

    total_rows = 0

    for db_cfg in DATABASES:
        db_path = os.path.join(LOCAL_DATA_DIR, db_cfg["file"])

        log.info("--- %s ---", db_cfg["file"])

        sqlite_conn = sqlite3.connect(db_path)
        sqlite_conn.execute("PRAGMA journal_mode=WAL")
        sqlite_conn.execute("PRAGMA synchronous=NORMAL")

        try:
            for table_name in db_cfg["tables"]:
                api_table = f"{db_cfg['name']}__{table_name}"
                count = pull_table(api_table, sqlite_conn, table_name)
                total_rows += count
        finally:
            sqlite_conn.close()

    log.info("=" * 60)
    log.info("拉取完成, 共 %d 行", total_rows)
    log.info("=" * 60)


def pull_table(api_table: str, sqlite_conn: sqlite3.Connection, sqlite_table: str) -> int:
    """拉取单表: API -> MySQL -> SQLite"""
    try:
        # 1. 检查远程表
        info = api_call("table_info", table=api_table)
        if "error" in info:
            log.info("  %-50s | 远程表不存在, 跳过", api_table)
            return 0

        row_count = info.get("row_count", 0)
        columns_info = info.get("columns", [])

        if row_count == 0:
            log.info("  %-50s | 远程空表, 跳过", api_table)
            return 0

        log.info("  %-50s | %d 列 x %d 行...", api_table, len(columns_info), row_count)

        # 2. 拉取全部数据
        data = api_call("select_all", table=api_table)
        if "error" in data:
            log.error("    拉取失败: %s", data["error"])
            return 0

        rows = data.get("rows", [])
        if not rows:
            return 0

        # 3. 推断列和类型
        col_names = list(rows[0].keys())
        col_types = infer_column_types(rows, col_names, columns_info)

        # 4. 重建 SQLite 表
        col_defs = [f'"{c}" {t}' for c, t in zip(col_names, col_types)]
        create_sql = f'CREATE TABLE "{sqlite_table}" ({", ".join(col_defs)})'

        sqlite_conn.execute("BEGIN")
        try:
            sqlite_conn.execute(f'DROP TABLE IF EXISTS "{sqlite_table}"')
            sqlite_conn.execute(create_sql)

            placeholders = ", ".join(["?"] * len(col_names))
            col_names_quoted = ", ".join(f'"{c}"' for c in col_names)
            insert_sql = f'INSERT INTO "{sqlite_table}" ({col_names_quoted}) VALUES ({placeholders})'

            batch_size = 500
            for batch in chunks(rows, batch_size):
                batch_values = []
                for row in batch:
                    values = []
                    for col in col_names:
                        val = row.get(col)
                        values.append(convert_value(val, col_types[col_names.index(col)]))
                    batch_values.append(tuple(values))
                sqlite_conn.executemany(insert_sql, batch_values)

            sqlite_conn.execute("COMMIT")
            log.info("    OK 拉取 %d 行", len(rows))
            return len(rows)

        except Exception as e:
            sqlite_conn.execute("ROLLBACK")
            raise e

    except Exception as e:
        log.error("    拉取失败: %s", e)
        return 0


def infer_column_types(rows: list, col_names: list, columns_info: list) -> list:
    """根据远程列类型推断 SQLite 列类型"""
    # 先查 API 返回的类型信息
    col_type_map = {}
    for ci in columns_info:
        name = ci.get("name", "")
        mtype = ci.get("type", "").lower()
        col_type_map[name] = mtype

    types = []
    for col in col_names:
        mtype = col_type_map.get(col, "")
        if "int" in mtype or "tinyint" in mtype:
            types.append("INTEGER")
        elif "double" in mtype or "float" in mtype or "real" in mtype:
            types.append("REAL")
        elif "blob" in mtype:
            types.append("BLOB")
        else:
            # 查实际值
            sample_vals = [row.get(col) for row in rows[:5] if row.get(col) is not None]
            if not sample_vals:
                types.append("TEXT")
                continue

            s = sample_vals[0]
            if isinstance(s, bool):
                types.append("INTEGER")
            elif isinstance(s, int):
                types.append("INTEGER")
            elif isinstance(s, float):
                types.append("REAL")
            else:
                types.append("TEXT")
    return types


def convert_value(val, col_type: str):
    """将 API 返回值转换为 SQLite 兼容类型"""
    if val is None:
        return None
    if col_type == "BLOB":
        # API 返回的 BLOB 是 hex 字符串
        if isinstance(val, str):
            try:
                return bytes.fromhex(val)
            except (ValueError, TypeError):
                return val.encode("utf-8", errors="replace")
        return val
    if col_type == "INTEGER":
        try:
            return int(val)
        except (ValueError, TypeError):
            return 0
    if col_type == "REAL":
        try:
            return float(val)
        except (ValueError, TypeError):
            return 0.0
    return str(val) if val is not None else None


# ============================================================
# 清理旧日志
# ============================================================
def cleanup_logs() -> None:
    if not os.path.isdir(LOG_DIR):
        return
    cutoff = time.time() - LOG_RETENTION_DAYS * 86400
    for fname in os.listdir(LOG_DIR):
        fpath = os.path.join(LOG_DIR, fname)
        if os.path.isfile(fpath) and os.path.getmtime(fpath) < cutoff:
            os.remove(fpath)


# ============================================================
# 主入口
# ============================================================
def main() -> None:
    if len(sys.argv) < 2:
        print(__doc__)
        sys.exit(1)

    cmd = sys.argv[1].lower()

    if cmd == "test":
        success = test_api()
        sys.exit(0 if success else 1)

    elif cmd == "test-local":
        test_local()

    elif cmd in {"push", "pull"}:
        if os.environ.get("ALLOW_LEGACY_REMOTE_DB_SYNC", "").strip().lower() not in {"1", "true", "yes"}:
            log.warning(
                "已禁用远程数据库同步：服务器/客户端均使用本地服务器模式；"
                "如确需执行旧版 InfinityFree 同步，显式设置 ALLOW_LEGACY_REMOTE_DB_SYNC=1。"
            )
            return
        if not test_api():
            sys.exit(1)
        if cmd == "push":
            push_all()
        else:
            pull_all()
        cleanup_logs()

    else:
        print(f"未知命令: {cmd}")
        print(__doc__)
        sys.exit(1)


if __name__ == "__main__":
    main()
