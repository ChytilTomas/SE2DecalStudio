"""Whether another program (Pillow) reads the compressed textures as Bc7Reader.cs does.
   dotnet bin/Release/net9.0/OfflineTests.dll bench-bc7 <folder>, then python check-bc7.py <folder>"""
import glob, os, sys
import numpy as np
from PIL import Image

bad = 0
for path in sorted(glob.glob(os.path.join(sys.argv[1], "*.dds"))):
    theirs = np.asarray(Image.open(path).convert("RGBA")).astype(int)
    ours = np.fromfile(path[:-4] + ".rgba", np.uint8).reshape(theirs.shape).astype(int)
    source = np.fromfile(path[:-4] + ".source", np.uint8).reshape(theirs.shape).astype(int)
    most = np.abs(theirs - ours).max()
    seen = np.abs(theirs * (theirs[..., 3:] / 255) - source * (source[..., 3:] / 255))[..., :3].max()
    print(f"{os.path.basename(path)}: differs from our reader by at most {most}, from the picture by at most {seen:.0f} of 255")
    bad += most > 0
sys.exit(bad)
