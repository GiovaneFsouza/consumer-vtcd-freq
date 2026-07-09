import sys
import glob
import pandas as pd
import matplotlib.pyplot as plt
import matplotlib.dates as mdates
from pathlib import Path

# ============================
# COLETA CSVs
# ============================
if len(sys.argv) > 1:
    paths = sys.argv[1:]
else:
    # Procura na pasta atual (publish) e subpastas comuns
    paths = sorted(glob.glob("lag_*.csv"))
    if not paths:
        paths = sorted(glob.glob("Project/bin/Debug/net10.0/lag_*.csv"))
    if not paths:
        paths = sorted(glob.glob("Project/bin/Release/net10.0/win-x64/publish/lag_*.csv"))
    if not paths:
        print("Nenhum CSV de lag encontrado.")
        print("Coloque o plot_lag.py na mesma pasta que os arquivos lag_*.csv")
        print("Ou use: python plot_lag.py <arquivo1.csv> <arquivo2.csv> ...")
        sys.exit(1)

print(f"{len(paths)} sessão(ões) encontrada(s):")
for p in paths: print(f"  {p}")

# ============================
# PLOT
# ============================
fig, (ax1, ax2) = plt.subplots(2, 1, figsize=(16, 8), sharex=False)

colors = plt.rcParams["axes.prop_cycle"].by_key()["color"]

for i, path in enumerate(paths):
    try:
        df = pd.read_csv(path, parse_dates=["second"])
    except Exception as e:
        print(f"Erro ao ler {path}: {e}")
        continue

    label = Path(path).stem.replace("lag_", "")  # ex: 20260607_012500
    color = colors[i % len(colors)]

    ax1.plot(df["second"], df["lag_mean_s"], label=f"{label} média", color=color, linewidth=0.9)
    ax1.plot(df["second"], df["lag_max_s"],  label=f"{label} máx",   color=color, linewidth=0.9, linestyle="--", alpha=0.6)
    ax2.plot(df["second"], df["msg_count"],  label=label,            color=color, linewidth=0.8)

ax1.set_ylabel("Lag (s)")
ax1.legend(fontsize=7, ncol=2)
ax1.grid(True, alpha=0.3)
ax1.xaxis.set_major_formatter(mdates.DateFormatter("%d/%m %H:%M"))

ax2.set_ylabel("Mensagens/s")
ax2.set_xlabel("Tempo (UTC)")
ax2.legend(fontsize=7, ncol=2)
ax2.grid(True, alpha=0.3)
ax2.xaxis.set_major_formatter(mdates.DateFormatter("%d/%m %H:%M"))

fig.autofmt_xdate()
plt.tight_layout()

out = "lag_report.png"
plt.savefig(out, dpi=150)
print(f"\nSalvo: {out}")
plt.show()
