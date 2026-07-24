<?php
/**
 * InfinityFree 数据库同步 API 代理
 * 
 * 部署: 将本文件上传到 InfinityFree htdocs 目录
 * 用法: POST JSON 到本文件，PHP 代理执行 MySQL 操作后返回结果
 * 
 * 安全: 仅接受带正确 AUTH_TOKEN 的请求，限制 SQL 操作类型
 */

// ============================================================
// 配置（与 Python config.py 保持一致）
// ============================================================
define('DB_HOST', 'sql210.infinityfree.com');
define('DB_USER', 'if0_42404313');
define('DB_PASS', 'ga62Mujz7G');
define('DB_NAME', 'if0_42404313_sakichan');

// 简易认证令牌（防止被滥用）
define('AUTH_TOKEN', 'sw_sync_2026_8f3a');

// 单次查询最大行数限制
define('MAX_ROWS', 50000);

// 增加超时和内存限制（InfinityFree 有限制但尽量设高）
set_time_limit(300);
ini_set('memory_limit', '256M');

// ============================================================
// 入口
// ============================================================
header('Content-Type: application/json; charset=utf-8');
header('Access-Control-Allow-Origin: *');
header('Access-Control-Allow-Methods: POST, GET, OPTIONS');
header('Access-Control-Allow-Headers: Content-Type, X-Auth-Token');

if ($_SERVER['REQUEST_METHOD'] === 'OPTIONS') {
    exit(0);
}

// 允许 GET 作为健康检查/预检（例如 JS 挑战、客户端 warm-up）
if ($_SERVER['REQUEST_METHOD'] === 'GET') {
    $token = $_SERVER['HTTP_X_AUTH_TOKEN'] ?? '';
    if ($token !== AUTH_TOKEN) {
        error_response(403, '认证失败');
    }
    json_response(['ok' => true, 'method' => 'GET']);
}

// 仅接受 POST
if ($_SERVER['REQUEST_METHOD'] !== 'POST') {
    error_response(405, '仅接受 POST 请求');
}

// 读取 JSON 输入
$raw = file_get_contents('php://input');
$body = json_decode($raw, true);
if (!$body || empty($body['action'])) {
    error_response(400, '无效的 JSON 或缺少 action 字段');
}

// 验证认证令牌
$token = $_SERVER['HTTP_X_AUTH_TOKEN'] ?? '';
if ($token !== AUTH_TOKEN) {
    error_response(403, '认证失败');
}

$action = $body['action'];

try {
    $conn = get_db();

    switch ($action) {
        case 'ping':
            json_response(['ok' => true, 'version' => $conn->server_info]);

        case 'list_tables':
            $result = $conn->query("SHOW TABLES");
            $tables = [];
            while ($row = $result->fetch_row()) {
                $tables[] = $row[0];
            }
            json_response(['tables' => $tables]);

        case 'table_info':
            $table = $body['table'] ?? '';
            if (!$table) error_response(400, '缺少 table 参数');
            $table = $conn->real_escape_string($table);
            $result = $conn->query("SHOW COLUMNS FROM `$table`");
            $cols = [];
            while ($row = $result->fetch_assoc()) {
                $cols[] = ['name' => $row['Field'], 'type' => $row['Type']];
            }
            $result2 = $conn->query("SELECT COUNT(*) as cnt FROM `$table`");
            $cnt = $result2->fetch_assoc()['cnt'];
            json_response(['table' => $table, 'columns' => $cols, 'row_count' => (int)$cnt]);

        case 'select_all':
            $table = $body['table'] ?? '';
            if (!$table) error_response(400, '缺少 table 参数');
            $table = $conn->real_escape_string($table);
            if (!table_exists($conn, $table)) {
                error_response(404, "表不存在: $table");
            }

            // 可选 columns/computed：避免列表查询拉取大体积 BLOB 列。
            // columns: 直接选取的实际列名；computed: 为该列生成非空标志 has_<列名>（不返回原始内容）。
            $columns = $body['columns'] ?? [];
            $computed = $body['computed'] ?? [];
            if (empty($columns) && empty($computed)) {
                $selectExpr = '*';
            } else {
                $parts = [];
                foreach ($columns as $col) {
                    if (column_exists($conn, $table, $col)) {
                        $parts[] = '`' . $conn->real_escape_string($col) . '`';
                    }
                }
                foreach ($computed as $col) {
                    if (column_exists($conn, $table, $col)) {
                        $colEsc = '`' . $conn->real_escape_string($col) . '`';
                        $parts[] = "(CASE WHEN $colEsc IS NOT NULL AND LENGTH($colEsc) > 0 THEN 1 ELSE 0 END) AS `has_$col`";
                    }
                }
                if (empty($parts)) {
                    error_response(400, 'columns/computed 均无匹配的有效列');
                }
                $selectExpr = implode(', ', $parts);
            }

            $result = $conn->query("SELECT $selectExpr FROM `$table` LIMIT " . MAX_ROWS);
            if (!$result) {
                error_response(500, "查询失败: " . $conn->error);
            }
            $rows = [];
            while ($row = $result->fetch_assoc()) {
                $rows[] = $row;
            }
            json_response(['table' => $table, 'rows' => $rows, 'count' => count($rows)]);

        case 'delete_all':
            $table = $body['table'] ?? '';
            if (!$table) error_response(400, '缺少 table 参数');
            $table = $conn->real_escape_string($table);
            // 检查表是否存在
            $check = $conn->query("SHOW TABLES LIKE '$table'");
            if ($check && $check->num_rows > 0) {
                $conn->query("DELETE FROM `$table`");
                $conn->query("ALTER TABLE `$table` AUTO_INCREMENT = 1");
            }
            json_response(['table' => $table, 'deleted' => true]);

        case 'insert_batch':
            $table = $body['table'] ?? '';
            $rows = $body['rows'] ?? [];
            $columns = $body['columns'] ?? [];
            if (!$table || empty($rows) || empty($columns)) {
                error_response(400, '缺少 table/rows/columns 参数');
            }
            $table = $conn->real_escape_string($table);

            // 获取目标表实际存在的列
            $actual_cols_result = $conn->query("SHOW COLUMNS FROM `$table`");
            if (!$actual_cols_result) {
                error_response(500, "表不存在: $table");
            }
            $actual_cols = [];
            while ($col_row = $actual_cols_result->fetch_assoc()) {
                $actual_cols[] = $col_row['Field'];
            }

            // 过滤：只保留目标表中存在的列
            $filtered_cols = array_values(array_intersect($columns, $actual_cols));
            if (empty($filtered_cols)) {
                error_response(500, "没有匹配的列");
            }

            $escaped_cols = array_map(function($c) use ($conn) {
                return '`' . $conn->real_escape_string($c) . '`';
            }, $filtered_cols);
            $col_str = implode(', ', $escaped_cols);

            $values_list = [];
            foreach ($rows as $row) {
                $vals = [];
                foreach ($filtered_cols as $col) {
                    $val = $row[$col] ?? null;
                    if ($val === null) {
                        $vals[] = 'NULL';
                    } else {
                        $vals[] = "'" . $conn->real_escape_string((string)$val) . "'";
                    }
                }
                $values_list[] = '(' . implode(', ', $vals) . ')';
            }

            // 分批插入（每次最多 100 行，避免 SQL 过长）
            $chunks = array_chunk($values_list, 100);
            $inserted = 0;
            foreach ($chunks as $chunk) {
                $sql = "INSERT INTO `$table` ($col_str) VALUES " . implode(', ', $chunk);
                $conn->query($sql);
                if ($conn->error) {
                    error_response(500, "插入失败: " . $conn->error);
                }
                $inserted += count($chunk);
            }

            json_response(['table' => $table, 'inserted' => $inserted]);

        case 'exec_ddl':
            // 执行 DDL 语句 (CREATE TABLE IF NOT EXISTS / CREATE INDEX 等)
            $sql = $body['sql'] ?? '';
            if (!$sql || strlen($sql) < 10) {
                error_response(400, '缺少 sql 参数');
            }
            $upper = strtoupper(trim($sql));
            if (strpos($upper, 'CREATE TABLE') !== 0
                && strpos($upper, 'CREATE INDEX') !== 0
                && strpos($upper, 'DROP TABLE') !== 0
                && strpos($upper, 'ALTER TABLE') !== 0) {
                error_response(400, '仅允许 CREATE TABLE / CREATE INDEX / DROP TABLE / ALTER TABLE 语句');
            }
            $conn->query($sql);
            if ($conn->error) {
                error_response(500, "DDL 执行失败: " . $conn->error);
            }
            json_response(['ddl_ok' => true]);

        case 'select_where':
            $table = $body['table'] ?? '';
            $column = $body['column'] ?? '';
            $value = $body['value'] ?? null;
            $limit = (int)($body['limit'] ?? 100);
            if (!$table || !$column || $value === null) {
                error_response(400, '缺少 table/column/value 参数');
            }
            if ($limit < 1) $limit = 1;
            if ($limit > MAX_ROWS) $limit = MAX_ROWS;
            $table = $conn->real_escape_string($table);
            if (!table_exists($conn, $table)) {
                error_response(404, "表不存在: $table");
            }
            if (!column_exists($conn, $table, $column)) {
                error_response(400, "列不存在: $column");
            }
            $colEsc = '`' . $conn->real_escape_string($column) . '`';
            $valEsc = "'" . $conn->real_escape_string((string)$value) . "'";
            $sql = "SELECT * FROM `$table` WHERE $colEsc = $valEsc LIMIT $limit";
            $result = $conn->query($sql);
            if (!$result) {
                error_response(500, "查询失败: " . $conn->error);
            }
            $rows = [];
            while ($row = $result->fetch_assoc()) {
                $rows[] = $row;
            }
            json_response(['table' => $table, 'rows' => $rows, 'count' => count($rows)]);

        case 'update_where':
            $table = $body['table'] ?? '';
            $set = $body['set'] ?? [];
            $whereColumn = $body['where_column'] ?? '';
            $whereValue = $body['where_value'] ?? null;
            if (!$table || empty($set) || !$whereColumn || $whereValue === null) {
                error_response(400, '缺少 table/set/where_column/where_value 参数');
            }
            $table = $conn->real_escape_string($table);
            if (!table_exists($conn, $table)) {
                error_response(404, "表不存在: $table");
            }
            if (!column_exists($conn, $table, $whereColumn)) {
                error_response(400, "列不存在: $whereColumn");
            }

            $setParts = [];
            foreach ($set as $col => $val) {
                if (!column_exists($conn, $table, $col)) {
                    continue;
                }
                $colEsc = '`' . $conn->real_escape_string($col) . '`';
                if ($val === null) {
                    $setParts[] = "$colEsc = NULL";
                } else {
                    $setParts[] = "$colEsc = '" . $conn->real_escape_string((string)$val) . "'";
                }
            }
            if (empty($setParts)) {
                error_response(400, 'set 中没有匹配的有效列');
            }

            $whereColEsc = '`' . $conn->real_escape_string($whereColumn) . '`';
            $whereValEsc = "'" . $conn->real_escape_string((string)$whereValue) . "'";
            $sql = "UPDATE `$table` SET " . implode(', ', $setParts) . " WHERE $whereColEsc = $whereValEsc";
            $conn->query($sql);
            if ($conn->error) {
                error_response(500, "更新失败: " . $conn->error);
            }
            json_response(['table' => $table, 'updated' => $conn->affected_rows]);

        case 'delete_where':
            $table = $body['table'] ?? '';
            $column = $body['column'] ?? '';
            $value = $body['value'] ?? null;
            $limit = (int)($body['limit'] ?? 1000);
            if (!$table || !$column || $value === null) {
                error_response(400, '缺少 table/column/value 参数');
            }
            if ($limit < 1) $limit = 1;
            if ($limit > MAX_ROWS) $limit = MAX_ROWS;
            $table = $conn->real_escape_string($table);
            if (!table_exists($conn, $table)) {
                error_response(404, "表不存在: $table");
            }
            if (!column_exists($conn, $table, $column)) {
                error_response(400, "列不存在: $column");
            }
            $colEsc = '`' . $conn->real_escape_string($column) . '`';
            $valEsc = "'" . $conn->real_escape_string((string)$value) . "'";
            $sql = "DELETE FROM `$table` WHERE $colEsc = $valEsc LIMIT $limit";
            $conn->query($sql);
            if ($conn->error) {
                error_response(500, "删除失败: " . $conn->error);
            }
            json_response(['table' => $table, 'deleted' => $conn->affected_rows]);

        default:
            error_response(400, "未知 action: $action");
    }

    $conn->close();
} catch (Exception $e) {
    error_response(500, $e->getMessage());
}

// ============================================================
// 辅助函数
// ============================================================
function get_db() {
    $conn = new mysqli(DB_HOST, DB_USER, DB_PASS, DB_NAME);
    if ($conn->connect_error) {
        error_response(500, "数据库连接失败: " . $conn->connect_error);
    }
    $conn->set_charset("utf8mb4");
    return $conn;
}

function table_exists($conn, $table) {
    $check = $conn->query("SHOW TABLES LIKE '$table'");
    return $check && $check->num_rows > 0;
}

function column_exists($conn, $table, $column) {
    $result = $conn->query("SHOW COLUMNS FROM `$table`");
    if (!$result) return false;
    while ($row = $result->fetch_assoc()) {
        if ($row['Field'] === $column) {
            return true;
        }
    }
    return false;
}

function json_response($data) {
    echo json_encode($data, JSON_UNESCAPED_UNICODE);
    exit;
}

function error_response($code, $msg) {
    http_response_code($code);
    echo json_encode(['error' => $msg], JSON_UNESCAPED_UNICODE);
    exit;
}
