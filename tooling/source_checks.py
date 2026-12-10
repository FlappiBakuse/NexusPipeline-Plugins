"""Check the declared versions, repository text and performance rules."""
from pathlib import Path
import sys

from source_lint import check_text, source_names
from version_guard import emit, inspect


def check_source(root):
    status = emit(inspect(root))
    if status:
        print(
            "  原因: version_guard 拦截了版本声明或基线，具体字段见上方诊断。\n"
            "  禁止绕过: 禁止修改 version-policy.json 放行或跳过版本守卫。\n"
            "  替代方案: 恢复已登记的版本值，按诊断修复声明；确需升版时先取得授权。\n"
            "  复验命令: python -B tooling/version_guard.py；通过后运行 python -B tooling/source_checks.py",
            file=sys.stderr,
        )
        return status
    status = check_text(root, source_names(root))
    if status:
        print(
            "  原因: source_lint 检出源码违规，文件位置和规则 ID 见上方诊断。\n"
            "  禁止绕过: 禁止放宽 lint-policy.json 或新增 lint-allow 来隐藏命中。\n"
            "  替代方案: 按命中规则的整改指引修改责任源码。\n"
            "  复验命令: python -B tooling/source_lint.py；通过后运行 python -B tooling/source_checks.py",
            file=sys.stderr,
        )
    return status


if __name__ == "__main__":
    raise SystemExit(check_source(Path(__file__).resolve().parents[1]))
