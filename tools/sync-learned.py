# -*- coding: utf-8 -*-
"""预警数据表自动同步（2026-08-29 建立，配合定时任务使用）
把游戏目录 mod 目录里的数据表与开发仓库对比，有更新则复制回仓库并 git 提交推送 dev。
（2026-09-20：attack-waves.bundled.json 已随波提醒功能下线一并移除）
（2026-10-11：attack-movesets.bundled.json 已随"只认官方表"清理删除，本脚本不再搬它；
 现在剩的两张都是从游戏 pak 解出来的官方静态表——重解一次落到游戏目录后，靠这里搬回仓库）
用法: python tools/sync-learned.py   （仓库根目录下执行）
"""
import hashlib
import os
import shutil
import subprocess
import sys
import datetime

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GAME_MOD = r"E:\Steam\steamapps\common\BlackMythWukong\b1\Binaries\Win64\CSharpLoader\Mods\WkAccess"
FILES = [
    "attack-warnings.bundled.json",
    "attack-skeletons.bundled.json",
]


def md5(path):
    h = hashlib.md5()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(65536), b""):
            h.update(chunk)
    return h.hexdigest()


def main():
    changed = []
    for name in FILES:
        src = os.path.join(GAME_MOD, name)
        dst = os.path.join(REPO, "csharp", "WkAccess", name)
        if not os.path.exists(src):
            continue
        if not os.path.exists(dst) or md5(src) != md5(dst):
            shutil.copy2(src, dst)
            changed.append(name)
    if not changed:
        print("no change")
        return 0

    stamp = datetime.datetime.now().strftime("%Y-%m-%d %H:%M")
    msg = "data: 预警表自动同步 %s（%s）" % (stamp, ", ".join(changed))
    subprocess.run(["git", "add"] + [os.path.join("csharp", "WkAccess", n) for n in FILES],
                   cwd=REPO, check=True)
    subprocess.run(["git", "commit", "-m", msg], cwd=REPO, check=True)
    subprocess.run(["git", "push", "origin", "dev"], cwd=REPO, check=True)
    print("synced:", ", ".join(changed))
    return 0


if __name__ == "__main__":
    sys.exit(main())
