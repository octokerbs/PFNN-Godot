"""Download the training data (~550 MB): original PFNN mocap and the Zombie style of 100STYLE.

  python download_data.py data/raw
"""
import os
import sys
import urllib.request
import zipfile

from remotezip import RemoteZip

out = sys.argv[1]
os.makedirs(out, exist_ok=True)
archive = os.path.join(out, "pfnn.zip")
if not os.path.exists(archive):
    print("pfnn.zip (500 MB)...")
    urllib.request.urlretrieve("https://theorangeduck.com/media/uploads/other_stuff/pfnn.zip", archive + ".part")
    os.rename(archive + ".part", archive)
zipfile.ZipFile(archive).extractall(out)
print("100STYLE zombie clips...")
# Reads only the needed members of the 1.4 GB archive.
with RemoteZip("https://zenodo.org/records/8127870/files/100STYLE.zip?download=1") as z:
    for name in z.namelist():
        if name.startswith("100STYLE/Zombie/") or name == "100STYLE/Frame_Cuts.csv":
            z.extract(name, out)
