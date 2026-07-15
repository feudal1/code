-- ============================================================
-- InfinityFree MySQL 建表脚本
-- 数据库: if0_42404313_sakichan
-- 主机:   sql210.infinityfree.com
-- 说明:   将 10 个 SQLite 数据库合并到一个 MySQL 库中
--         表名前缀为原数据库名，用双下划线分隔
-- ============================================================

-- 可通过 phpMyAdmin 或 mysql CLI 执行此脚本

-- ============================================================
-- 1. bom_workflow (BOM 工作流)
-- ============================================================
CREATE TABLE IF NOT EXISTS bom_workflow__bom_exports (
    id INT AUTO_INCREMENT PRIMARY KEY,
    assembly_path TEXT NOT NULL,
    export_type VARCHAR(50) NOT NULL,
    excel_path TEXT NOT NULL,
    assembly_display_name TEXT,
    exported_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE KEY uk_be_assembly_export (assembly_path(255), export_type)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS bom_workflow__bom_export_items (
    id INT AUTO_INCREMENT PRIMARY KEY,
    export_id INT NOT NULL,
    row_index INT NOT NULL,
    part_name TEXT NOT NULL,
    quantity INT NOT NULL DEFAULT 1,
    dimension TEXT,
    category_group TEXT NOT NULL,
    paint_status TEXT,
    paint_color TEXT,
    is_produced INTEGER NOT NULL DEFAULT 0,
    production_status TEXT NOT NULL DEFAULT '未提交',
    UNIQUE KEY uk_bei_export_row (export_id, row_index),
    FOREIGN KEY (export_id) REFERENCES bom_workflow__bom_exports(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS bom_workflow__bom_export_item_children (
    id INT AUTO_INCREMENT PRIMARY KEY,
    export_id INT NOT NULL,
    parent_part_name TEXT NOT NULL,
    row_index INT NOT NULL DEFAULT 0,
    part_name TEXT NOT NULL,
    quantity INT NOT NULL DEFAULT 1,
    dimension TEXT,
    category_group TEXT NOT NULL,
    paint_status TEXT,
    paint_color TEXT,
    FOREIGN KEY (export_id) REFERENCES bom_workflow__bom_exports(id) ON DELETE CASCADE
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS bom_workflow__bom_export_item_status_log (
    id INT AUTO_INCREMENT PRIMARY KEY,
    export_id INT NOT NULL,
    part_name TEXT NOT NULL,
    category_group TEXT NOT NULL,
    production_status TEXT NOT NULL,
    changed_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 2. part_drawing_dimensions (出图尺寸历史)
-- ============================================================
CREATE TABLE IF NOT EXISTS part_drawing_dimensions__part_drawing_dimensions (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_name TEXT NOT NULL,
    file_path TEXT NOT NULL,
    drw_path TEXT,
    category TEXT,
    spec_dimension TEXT,
    unfolded_dimension TEXT,
    surface_area INT,
    thumbnail_png LONGBLOB,
    quantity INT NOT NULL DEFAULT 1,
    assembly_path TEXT,
    source TEXT,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    thickness_mm DOUBLE,
    is_stainless TINYINT NOT NULL DEFAULT 0,
    material_display TEXT,
    is_cut TINYINT NOT NULL DEFAULT 0,
    part_path TEXT,
    paint_color TEXT,
    is_painted TINYINT NOT NULL DEFAULT 0,
    part_modification_time TEXT
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 3. painted_parts_vector (喷漆件向量库)
-- ============================================================
CREATE TABLE IF NOT EXISTS painted_parts_vector__painted_parts (
    id INT AUTO_INCREMENT PRIMARY KEY,
    document_name TEXT NOT NULL,
    file_path TEXT NOT NULL,
    doc_type VARCHAR(20) NOT NULL,
    label TEXT NOT NULL DEFAULT '喷漆件',
    embed_text TEXT NOT NULL,
    embedding_json LONGTEXT,
    paint_color TEXT NOT NULL DEFAULT '',
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    UNIQUE KEY uk_pp_doc_name (document_name(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 4. part_dimension_changes (零件尺寸变更记录)
-- ============================================================
CREATE TABLE IF NOT EXISTS part_dimension_changes__dimension_change_records (
    id INT AUTO_INCREMENT PRIMARY KEY,
    match_key TEXT NOT NULL,
    match_type VARCHAR(50) NOT NULL DEFAULT 'functional_component_contains',
    feature_description TEXT NOT NULL,
    geometry_type VARCHAR(50) NOT NULL DEFAULT 'circle_diameter',
    old_value_mm DOUBLE NOT NULL,
    new_value_mm DOUBLE NOT NULL,
    tolerance_mm DOUBLE NOT NULL DEFAULT 0.05,
    note TEXT,
    enabled TINYINT NOT NULL DEFAULT 1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 5. ai_equation_links (AI 方程式关联)
-- ============================================================
CREATE TABLE IF NOT EXISTS ai_equation_links__ai_equation_links (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_path TEXT NOT NULL,
    part_name TEXT NOT NULL,
    feature_name TEXT NOT NULL,
    feature_type_name TEXT NOT NULL,
    dimension_full_name TEXT NOT NULL,
    dimension_name TEXT NOT NULL,
    dimension_value_mm DOUBLE NOT NULL DEFAULT 0,
    dimension_type TEXT NOT NULL,
    variable_name TEXT NOT NULL,
    equation_expression TEXT NOT NULL,
    equation_index INT NOT NULL DEFAULT -1,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    UNIQUE KEY uk_ael_unique (part_path(255), dimension_full_name(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 6. part_thumbnails (零件缩略图)
-- ============================================================
CREATE TABLE IF NOT EXISTS part_thumbnails__part_thumbnails (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_name TEXT NOT NULL,
    part_path TEXT,
    thumbnail_png LONGBLOB NOT NULL,
    source TEXT,
    file_size INT,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 7. part_assembly_membership (零件-装配体索引)
-- ============================================================
CREATE TABLE IF NOT EXISTS part_assembly_membership__part_assembly_members (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_name TEXT NOT NULL,
    part_path TEXT NOT NULL,
    drw_path TEXT,
    assembly_name TEXT NOT NULL,
    assembly_path TEXT NOT NULL,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE KEY uk_pam_uniq (part_path(255), assembly_path(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS part_assembly_membership__assembly_registry (
    id INT AUTO_INCREMENT PRIMARY KEY,
    assembly_name TEXT NOT NULL,
    assembly_path TEXT NOT NULL,
    updated_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE KEY uk_ar_assembly_path (assembly_path(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 8. part_modifications (零件修改记录)
-- ============================================================
CREATE TABLE IF NOT EXISTS part_modifications__part_modifications (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_name TEXT NOT NULL,
    part_path TEXT,
    drw_path TEXT,
    dimension_mm DOUBLE,
    dimension_display TEXT NOT NULL,
    dimension_name TEXT,
    annotation_name TEXT,
    source TEXT NOT NULL,
    created_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE KEY uk_pm_part_name (part_name(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 9. assembly_refresh_records (装配体刷新记录)
-- ============================================================
CREATE TABLE IF NOT EXISTS assembly_refresh_records__assembly_refresh_records (
    id INT AUTO_INCREMENT PRIMARY KEY,
    assembly_name TEXT NOT NULL,
    assembly_path TEXT NOT NULL,
    thumbnail_png LONGBLOB,
    first_refreshed_at DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE KEY uk_arr_assembly_path (assembly_path(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- ============================================================
-- 10. topology_labels (拓扑标注库)
-- ============================================================
CREATE TABLE IF NOT EXISTS topology_labels__parts (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_name TEXT NOT NULL,
    file_path TEXT NOT NULL,
    thumbnail_png LONGBLOB,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    UNIQUE KEY uk_tl_parts (part_name(255), file_path(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__bodies (
    id INT AUTO_INCREMENT PRIMARY KEY,
    part_id INT NOT NULL,
    body_name TEXT NOT NULL,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (part_id) REFERENCES topology_labels__parts(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_bodies (part_id, body_name(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__faces (
    id INT AUTO_INCREMENT PRIMARY KEY,
    body_id INT NOT NULL,
    face_index INT NOT NULL,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (body_id) REFERENCES topology_labels__bodies(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_faces (body_id, face_index)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__wl_results (
    id INT AUTO_INCREMENT PRIMARY KEY,
    body_id INT NOT NULL,
    iteration INT NOT NULL,
    label_frequencies TEXT NOT NULL,
    FOREIGN KEY (body_id) REFERENCES topology_labels__bodies(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_wl_results (body_id, iteration)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__face_wl_results (
    id INT AUTO_INCREMENT PRIMARY KEY,
    face_id INT NOT NULL,
    iteration INT NOT NULL,
    label_frequencies TEXT NOT NULL,
    FOREIGN KEY (face_id) REFERENCES topology_labels__faces(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_face_wl (face_id, iteration)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__user_labels (
    id INT AUTO_INCREMENT PRIMARY KEY,
    body_id INT NOT NULL,
    label_category TEXT NOT NULL,
    label_value TEXT NOT NULL,
    confidence DOUBLE DEFAULT 1.0,
    notes TEXT,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (body_id) REFERENCES topology_labels__bodies(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_user_labels (body_id, label_category(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__face_user_labels (
    id INT AUTO_INCREMENT PRIMARY KEY,
    face_id INT NOT NULL,
    label_category TEXT NOT NULL,
    label_value TEXT NOT NULL,
    confidence DOUBLE DEFAULT 1.0,
    notes TEXT,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    FOREIGN KEY (face_id) REFERENCES topology_labels__faces(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_face_user_labels (face_id, label_category(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__assemblies (
    id INT AUTO_INCREMENT PRIMARY KEY,
    assembly_name TEXT NOT NULL,
    file_path TEXT NOT NULL,
    part_count INT NOT NULL DEFAULT 0,
    face_count INT NOT NULL DEFAULT 0,
    wl_iteration INT NOT NULL DEFAULT 1,
    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
    UNIQUE KEY uk_tl_assemblies (assembly_name(255), file_path(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__assembly_parts (
    id INT AUTO_INCREMENT PRIMARY KEY,
    assembly_id INT NOT NULL,
    part_name TEXT NOT NULL,
    file_path TEXT NOT NULL,
    FOREIGN KEY (assembly_id) REFERENCES topology_labels__assemblies(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_assembly_parts (assembly_id, file_path(255))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

CREATE TABLE IF NOT EXISTS topology_labels__assembly_wl_faces (
    id INT AUTO_INCREMENT PRIMARY KEY,
    assembly_part_id INT NOT NULL,
    body_name TEXT NOT NULL,
    face_index INT NOT NULL,
    face_type TEXT NOT NULL,
    area DOUBLE NOT NULL,
    wl_label TEXT NOT NULL,
    FOREIGN KEY (assembly_part_id) REFERENCES topology_labels__assembly_parts(id) ON DELETE CASCADE,
    UNIQUE KEY uk_tl_assembly_wl_faces (assembly_part_id, body_name(255), face_index)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4;

-- 索引（部分常用查询优化）
CREATE INDEX idx_beic_export_parent ON bom_workflow__bom_export_item_children(export_id, parent_part_name(255));
CREATE INDEX idx_bei_category ON bom_workflow__bom_export_items(category_group(255));
CREATE INDEX idx_pdd_part_name ON part_drawing_dimensions__part_drawing_dimensions(part_name(255));
CREATE INDEX idx_pdd_assembly_path ON part_drawing_dimensions__part_drawing_dimensions(assembly_path(255));
CREATE INDEX idx_pdd_created_at ON part_drawing_dimensions__part_drawing_dimensions(created_at);
CREATE INDEX idx_dcr_match_key ON part_dimension_changes__dimension_change_records(match_key(255));
CREATE INDEX idx_dcr_enabled ON part_dimension_changes__dimension_change_records(enabled);
CREATE INDEX idx_pam_assembly_path ON part_assembly_membership__part_assembly_members(assembly_path(255));
CREATE INDEX idx_pm_created_at ON part_modifications__part_modifications(created_at);
