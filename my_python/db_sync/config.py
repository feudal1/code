"""
数据库同步配置
旧版 InfinityFree 同步工具默认关闭；工作项目助手改为本地服务器提供数据。
"""

import os

# ============================================================
# InfinityFree PHP API 代理
# ============================================================
# 旧版远程同步地址仅在显式开启 ALLOW_LEGACY_REMOTE_DB_SYNC=1 时使用。
API_BASE_URL = os.environ.get("DB_SYNC_API_BASE_URL", "").strip()
API_AUTH_TOKEN = os.environ.get("DB_SYNC_API_AUTH_TOKEN", "sw_sync_2026_8f3a").strip()

# ============================================================
# 本地 SQLite 数据库列表
# ============================================================
LOCAL_DATA_DIR = (os.environ.get("SW_DATA_DIR", r"E:\my_data") or r"E:\my_data").strip()

DATABASES = [
    {
        "name": "bom_workflow",
        "file": "bom_workflow.db",
        "tables": [
            "bom_exports",
            "bom_export_items",
            "bom_export_item_children",
            "bom_export_item_status_log",
        ],
    },
    {
        "name": "part_drawing_dimensions",
        "file": "part_drawing_dimensions.db",
        "tables": [
            "part_drawing_dimensions",
        ],
    },
    {
        "name": "painted_parts_vector",
        "file": "painted_parts_vector.db",
        "tables": [
            "painted_parts",
        ],
    },
    {
        "name": "part_dimension_changes",
        "file": "part_dimension_changes.db",
        "tables": [
            "dimension_change_records",
        ],
    },
    {
        "name": "ai_equation_links",
        "file": "ai_equation_links.db",
        "tables": [
            "ai_equation_links",
        ],
    },
    {
        "name": "part_thumbnails",
        "file": "part_thumbnails.db",
        "tables": [
            "part_thumbnails",
        ],
    },
    {
        "name": "part_assembly_membership",
        "file": "part_assembly_membership.db",
        "tables": [
            "part_assembly_members",
            "assembly_registry",
        ],
    },
    {
        "name": "part_modifications",
        "file": "part_modifications.db",
        "tables": [
            "part_modifications",
        ],
    },
    {
        "name": "assembly_refresh_records",
        "file": "assembly_refresh_records.db",
        "tables": [
            "assembly_refresh_records",
        ],
    },
    {
        "name": "topology_labels",
        "file": "topology_labels.db",
        "tables": [
            "parts",
            "bodies",
            "faces",
            "wl_results",
            "face_wl_results",
            "user_labels",
            "face_user_labels",
            "assemblies",
            "assembly_parts",
            "assembly_wl_faces",
        ],
    },
]

# ============================================================
# 日志
# ============================================================
LOG_DIR = r"E:\my_data\db_sync_logs"
LOG_RETENTION_DAYS = 30
