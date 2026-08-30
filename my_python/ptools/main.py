#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
统一工具入口（无第三方依赖，标准库 argparse 分发）：装饰器自动发现命令
用法：
    p pdf merge file1.pdf file2.pdf
    p llm reset --confirm
    p search <关键词>
    p list

也可以用模块方式启动（命令桥内部就是这种调用）：
    python -m ptools.main ue replace-materials
"""
import argparse
import inspect
import os
import sys
import types
import typing
from pathlib import Path

# 添加项目根目录到 Python 路径
PROJECT_ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, PROJECT_ROOT)

from ptools import COMMAND_REGISTRY, MAIN_COMMAND_REGISTRY

# 导入 cmd_wrappers / 内嵌命令模块以注册所有命令包装器（逐个导入，缺依赖的跳过）
for _module in (
    "ptools.cmd_wrappers.blender_commands",
    "ptools.cmd_wrappers.cad_commands",
    "ptools.cmd_wrappers.llm_commands",
    "ptools.cmd_wrappers.pdf_commands",
    "ptools.cmd_wrappers.ue_commands",
    "ptools.cmd_wrappers.memory_commands",
):
    try:
        __import__(_module)
    except (ImportError, ModuleNotFoundError):
        pass

# 内置命令（只挂在 CLI 主层级，不进注册表，与旧 typer 版行为一致）
BUILTIN_COMMANDS = []


def _builtin(name, aliases=()):
    def decorator(func):
        BUILTIN_COMMANDS.append({"name": name, "aliases": tuple(aliases), "function": func})
        return func
    return decorator


@_builtin("list", aliases=("list-all",))
def list_all_cmd():
    """列出所有已注册的命令"""
    print_command_overview()


@_builtin("search", aliases=("s", "skill-search"))
def skill_search_cmd(keyword: str, threshold: float = 0.5):
    """从已注册的命令中模糊搜索（--threshold 设相似度阈值）"""
    from ptools.command_search import search_registered_commands

    print(f"\n搜索关键词：{keyword}\n")
    results = search_registered_commands(
        keyword,
        threshold=threshold,
        include_csharp_export=False,
    )
    if results:
        print(f"找到 {len(results)} 个匹配结果:\n")
        for i, r in enumerate(results, 1):
            print(f"{i}. [{r['group']}] 相似度：{r['score']}")
            print(f"   命令：{r['name']}")
            print(f"   描述：{r['help']}")
            print(f"   用法：{r['usage']}")
            print('-' * 60)
    else:
        print("未找到相关命令")
    print("\n提示：使用 'p <命令组>' 查看该组所有可用命令")


def _doc_summary(func):
    """取 docstring 第一行作为命令帮助"""
    doc = (func.__doc__ or "").strip()
    return doc.splitlines()[0].strip() if doc else ""


def _unwrap_type(annotation):
    """解析 Optional[X] / List[X] / Union 注解，返回 (是否列表, 标量类型)"""
    if annotation is inspect.Parameter.empty or annotation is None:
        return False, str
    origin = typing.get_origin(annotation)
    if origin is None:
        if annotation in (list, typing.List):
            return True, str
        return False, annotation
    if origin is list:
        args = typing.get_args(annotation)
        return True, _unwrap_type(args[0] if args else str)[1]
    if origin is typing.Union or (hasattr(types, "UnionType") and origin is types.UnionType):
        # Optional[X] 之类：取第一个非 None 的类型
        for arg in typing.get_args(annotation):
            if arg is type(None):
                continue
            is_list, scalar = _unwrap_type(arg)
            if is_list or scalar is not str:
                return is_list, scalar
        return False, str
    return False, str


def _scalar_type(t):
    """把注解映射为 argparse 支持的标量类型"""
    if t in (str, int, float, Path):
        return t
    if isinstance(t, type):
        try:
            if issubclass(t, Path):
                return Path
            if issubclass(t, bool):
                return bool
            if issubclass(t, int):
                return int
            if issubclass(t, float):
                return float
            if issubclass(t, str):
                return str
        except TypeError:
            pass
    return str


def _add_func_args(parser, func):
    """按函数签名给子命令 parser 加参数：

    - 必填参数（无默认值）→ 位置参数
    - 带默认值的标量参数 → --参数名 选项（下划线转连字符）
    - bool 参数 → 开关（store_true）
    - 列表参数 → nargs='*'
    """
    for param in inspect.signature(func).parameters.values():
        if param.kind in (param.VAR_POSITIONAL, param.VAR_KEYWORD):
            continue
        is_list, scalar = _unwrap_type(param.annotation)
        scalar = _scalar_type(scalar)
        has_default = param.default is not inspect.Parameter.empty
        default = param.default if has_default else None

        if scalar is bool and not is_list:
            parser.add_argument(
                "--" + param.name.replace("_", "-"),
                dest=param.name,
                action="store_true",
                default=bool(default),
            )
        elif is_list:
            if has_default:
                parser.add_argument(
                    param.name,
                    nargs="*",
                    type=scalar,
                    default=default if default is not None else [],
                )
            else:
                parser.add_argument(param.name, nargs="*", type=scalar)
        elif has_default:
            parser.add_argument(
                "--" + param.name.replace("_", "-"),
                dest=param.name,
                type=scalar,
                default=default,
            )
        else:
            parser.add_argument(param.name, type=scalar)


def _call_from_namespace(func, ns):
    """把解析结果转成函数参数调用（去掉内部键）"""
    param_names = inspect.signature(func).parameters.keys()
    kwargs = {k: v for k, v in vars(ns).items() if not k.startswith("_") and k in param_names}
    func(**kwargs)


def print_command_overview():
    """打印所有命令组和命令"""
    all_commands = get_all_commands_with_builtins()

    total_commands = 0
    for group_data in all_commands.values():
        total_commands += len(group_data.get("commands", []))

    print("=" * 70)
    print("已注册的命令列表")
    print("=" * 70)

    for group_name, group_data in sorted(all_commands.items()):
        print(f"\n{group_name}: {group_data.get('help', '')}")
        commands = group_data.get("commands", [])
        if commands:
            for cmd in commands:
                print(f"  - {cmd.get('name', '')}: {cmd.get('help', '')}")
        else:
            print("  (暂无详细命令信息)")
        print(f"  用法：p {group_name}")

    print("\n" + "=" * 70)
    print(f"共 {len(all_commands)} 个命令组，{total_commands} 个具体命令")
    print("使用 'p <命令组>' 查看组内命令")
    print("使用 'p search <关键词>' 搜索命令")
    print("=" * 70)


def get_all_commands_with_builtins():
    """注册表 + 内置命令（用于 list 展示）"""
    from ptools import get_all_commands

    result = get_all_commands()
    result["[内置]"] = {
        "help": "主层级命令",
        "commands": [
            {"name": c["name"], "help": _doc_summary(c["function"])}
            for c in BUILTIN_COMMANDS
        ],
    }
    return result


def _add_cli_command(subs, name, func, help_text=None):
    p = subs.add_parser(name, help=help_text or _doc_summary(func), description=func.__doc__)
    _add_func_args(p, func)
    p.set_defaults(_func=func)
    return p


def _build_parser():
    """构建 argparse 解析树：根 →（内置/主应用命令、命令组 → 命令）"""
    parser = argparse.ArgumentParser(
        prog="p",
        description="统一工具入口 - 包含 PDF、UE、CAD、LLM、Blender 等多种工具",
    )
    subs = parser.add_subparsers(dest="_root")

    # 内置命令（含别名）
    for cmd in BUILTIN_COMMANDS:
        first = None
        for alias in (cmd["name"],) + cmd["aliases"]:
            p = _add_cli_command(subs, alias, cmd["function"])
            if first is None:
                first = p
            p.set_defaults(_func=cmd["function"])

    # 主应用命令（无组层级）
    for cmd in MAIN_COMMAND_REGISTRY:
        func = cmd["function"]
        if func is None:
            continue
        _add_cli_command(subs, cmd["name"], func, help_text=cmd["help"])

    # 命令组
    for group_name, group_data in COMMAND_REGISTRY.items():
        group_p = subs.add_parser(
            group_name,
            help=group_data.get("help", ""),
            description=group_data.get("help", ""),
        )
        group_p.set_defaults(_group=group_name)
        group_subs = group_p.add_subparsers(dest="_command")
        for cmd in group_data.get("commands", []):
            func = cmd.get("function")
            if func is None:
                continue
            _add_cli_command(group_subs, cmd["name"], func, help_text=cmd["help"])

    return parser


def main(argv=None):
    parser = _build_parser()
    ns = parser.parse_args(argv)

    func = getattr(ns, "_func", None)
    if func is not None:
        _call_from_namespace(func, ns)
        return

    group = getattr(ns, "_group", None)
    if group:
        # 只输入了组名：列出该组命令
        group_data = COMMAND_REGISTRY.get(group, {})
        print(f"\n{group}: {group_data.get('help', '')}")
        commands = group_data.get("commands", [])
        if commands:
            for cmd in commands:
                print(f"  - {cmd.get('name', '')}: {cmd.get('help', '')}")
            print(f"\n用法：p {group} <命令>")
        else:
            print("  (暂无命令)")
        return

    # 无任何参数：打印总览
    print_command_overview()


if __name__ == "__main__":
    main()
