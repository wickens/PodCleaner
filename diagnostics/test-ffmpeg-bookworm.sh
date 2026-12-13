#!/bin/sh
set -eu

# Standalone comparison: no Perfect Pod app, feed publishing or dashboard settings.
test_dir=/mnt/perfect-pod-temp/perfect-pod-temp/manual-test
if ! mountpoint -q /mnt/perfect-pod-temp; then
  echo 'STOP: NAS share is not mounted.' >&2
  exit 1
fi
if ! sudo test -f "$test_dir/source.mp3"; then
  echo 'STOP: source.mp3 is missing from the NAS manual-test folder.' >&2
  exit 1
fi

exec sudo docker run --rm \
  --name perfect-pod-ffmpeg-bookworm-test \
  --memory=1g --memory-swap=1g --cpus=1 \
  --mount "type=bind,src=$test_dir,dst=/work" \
  podcast-ffmpeg:bookworm \
  -n -i /work/source.mp3 \
  -filter_complex '[0:a]atrim=start=0.000:end=1771.188,asetpts=PTS-STARTPTS[a0];[0:a]atrim=start=1884.295:end=3113.500,asetpts=PTS-STARTPTS[a1];[0:a]atrim=start=3231.289:end=4791.108,asetpts=PTS-STARTPTS[a2];[0:a]atrim=start=4902.199:end=6610.573,asetpts=PTS-STARTPTS[a3];[a0][a1][a2][a3]concat=n=4:v=0:a=1[outa]' \
  -map '[outa]' -c:a libmp3lame -q:a 2 /work/cleaned-bookworm-test.mp3
