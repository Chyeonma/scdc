#!/bin/sh
set -eu
cd "$(dirname "$0")"
export SCDC_AI_HOME="${SCDC_AI_HOME:-$(cd ../.. && pwd)/.local/ai}"
export OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1
python3 assets.py
paddle2onnx --model_dir "$SCDC_AI_HOME/vi" --model_filename inference.json \
  --params_filename inference.pdiparams --save_file "$SCDC_AI_HOME/models/vi.onnx" --opset_version 14 --optimize_tool None
cp "$SCDC_AI_HOME/vi/inference.yml" "$SCDC_AI_HOME/models/vi.yml"
python3 train.py
mkdir -p "$SCDC_AI_HOME/round2"
cp "$SCDC_AI_HOME/models/svm.joblib" "$SCDC_AI_HOME/round2/baseline.joblib"
cp "$SCDC_AI_HOME/models/metrics.json" "$SCDC_AI_HOME/round2/baseline.json"
python3 retrain.py
python3 calibrate.py
python3 tune.py
cp "$SCDC_AI_HOME/round3/candidate.joblib" "$SCDC_AI_HOME/models/svm.tmp"
mv "$SCDC_AI_HOME/models/svm.tmp" "$SCDC_AI_HOME/models/svm.joblib"
cp "$SCDC_AI_HOME/round3/metrics.json" "$SCDC_AI_HOME/models/metrics.json"
