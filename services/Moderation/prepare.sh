#!/bin/sh
set -eu
cd "$(dirname "$0")"
export SCDC_AI_HOME="${SCDC_AI_HOME:-$(cd ../.. && pwd)/.local/ai}"
export OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1
python3 assets.py
paddle2onnx --model_dir "$SCDC_AI_HOME/vi" --model_filename inference.json \
  --params_filename inference.pdiparams --save_file "$SCDC_AI_HOME/models/vi.onnx" --opset_version 14 --optimize_tool None
cp "$SCDC_AI_HOME/vi/inference.yml" "$SCDC_AI_HOME/models/vi.yml"
mkdir -p "$SCDC_AI_HOME/round2"
# The deployed model reads the verified datasets directly. Baselines are for evaluation only.
if [ "${1:-}" != "--runtime" ]; then
  python3 train.py
  cp "$SCDC_AI_HOME/models/svm.joblib" "$SCDC_AI_HOME/round2/baseline.joblib"
  cp "$SCDC_AI_HOME/models/metrics.json" "$SCDC_AI_HOME/round2/baseline.json"
  python3 retrain.py
  python3 calibrate.py
fi
python3 tune.py
cp "$SCDC_AI_HOME/round3/candidate.joblib" "$SCDC_AI_HOME/models/svm.tmp"
mv "$SCDC_AI_HOME/models/svm.tmp" "$SCDC_AI_HOME/models/svm.joblib"
cp "$SCDC_AI_HOME/round3/metrics.json" "$SCDC_AI_HOME/models/metrics.json"

if [ "${1:-}" = "--runtime" ]; then
  for file in image.onnx det.onnx vi.onnx vi.yml svm.joblib; do
    if [ ! -s "/models/$file" ]; then
      cp "$SCDC_AI_HOME/models/$file" "/models/$file.part"
      mv "/models/$file.part" "/models/$file"
    fi
  done
fi
