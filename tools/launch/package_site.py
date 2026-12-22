"""Finalize a static tour using a verified 0.33 source snapshot. Never uploads or runs Setup."""
import argparse, hashlib, json, re, shutil, zipfile
from pathlib import Path, PurePosixPath

ROOT=Path(__file__).resolve().parents[2]
NAME='Parity-0.33.1'
SHA='97cb3c327a85ff5b4ebd8429921b4042ec2721255d15c477c4f8d2f4110dc9c5'
SRC='ebdd470435d5fb79d3e36d5985a3475a0974bb0d27df429b90c6b173379c42a2'
SIDECAR='1f642ead8533947abb1985b4f164fc4057bacd87a0fefe26c8d089d56abb3a25'
TOUR='build.mjs capture.py film.html film.py frame.js index.html interactions.js package_site.py press.html press.py README.md score.py site.css site.js verify.py'.split()
EXTRAS=['README.md','docs/help.md','docs/release-0.33.md','docs/media/overview-033.png','docs/media/tray-033.png']+['tools/launch/'+name for name in TOUR]
def digest(file):
    with file.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()
def need(condition,msg):
    if not condition: raise RuntimeError(msg)
def candidate(directory):
    exe=directory/(NAME+'-Setup-x64.exe')
    checksum=directory/(exe.name+'.sha256')
    source=directory/(NAME+'-source.zip')
    need(digest(exe)==SHA and digest(checksum)==SIDECAR and digest(source)==SRC,'Candidate bytes changed. Review release checks and tour pins.')
    need(checksum.read_text().strip()==SHA+'  '+exe.name,'Incorrect installer name or checksum')
    src={}
    with zipfile.ZipFile(source) as z:
        for item in z.namelist():
            parts=PurePosixPath(item).parts
            need(item.startswith(NAME+'/') and len(parts)>1 and '..' not in parts and '\\' not in item,'Invalid source path')
            path='/'.join(parts[1:])
            need(path not in src and parts[1]!='.git','Duplicate or reserved path')
            src[path]=z.read(item)
    need(len(src)==650,'Source file count changed')
    manifest=directory/'build-inputs.json'
    if manifest.is_file():
        m=json.loads(manifest.read_text(encoding='utf-8-sig'))
        need(m['sourceZip']==SRC and m['source']=={k:hashlib.sha256(v).hexdigest() for k,v in src.items()},'Wrong source manifest')
    for k in src:
        if k in EXTRAS or not k.startswith(('ui/','src/WPods/locales/en-US.json','docs/media/')):continue
        if k.startswith('ui/tools/'):continue
        local=(ROOT/k).read_bytes()
        # Permit checkout line ending conversion, but require all frontend content.
        need(local.replace(b'\r\n',b'\n')==src[k].replace(b'\r\n',b'\n'),'UI source changed: '+k)
    return src
def combined(src):
    return {**src,**{k:(ROOT/k).read_bytes() for k in EXTRAS}}
def write_source(src,target):
    target.parent.mkdir(exist_ok=True,parents=True)
    with zipfile.ZipFile(target,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9) as z:
        for name,b in sorted(src.items()):
            header=zipfile.ZipInfo(NAME+'/'+name,(2026,12,22,0,0,0))
            header.compress_type=zipfile.ZIP_DEFLATED
            header.create_system=3
            header.external_attr=0o100644<<16
            z.writestr(header,b)
    with zipfile.ZipFile(target) as check:
        need(check.testzip() is None and len(check.namelist())==len(src),'Bad demo source archive')
def finalize(directory,dest):
    src=candidate(directory)
    web=dest/'web'
    public_src=combined(src)
    write_source(public_src,web/'source'/(NAME+'-demo-source.zip'))
    for name in ('LICENSE','THIRD-PARTY-NOTICES.txt'):
        (web/name).write_bytes(src[name])
    (web/'.nojekyll').write_bytes(b'')
    def check_page(text):
        for value in [SHA,SIDECAR,NAME+'-demo-source.zip','THIRD-PARTY-NOTICES.txt','sandbox="allow-scripts"','https://owenawsong.github.io/parity/social.png']:
            need(value in text,'Missing '+value)
        need(not re.search(r'(?i)(?:file:///|C:\\Users\\|Owen.{0,5}AirPods|github_pat_|gh[pousr]_[A-Za-z0-9_]{30,})',text),'Local path or sensitive value detected')
    hosted=(web/'index.html').read_text(encoding='utf8')
    check_page(hosted);check_page((dest/'index.html').read_text(encoding='utf8'))
    art=set(re.findall(r'"\./art/([A-Za-z0-9_.-]+)"',hosted))
    need(len(art)>10,'Artwork index missing')
    permitted={'social.png','ui.js','index.html','LICENSE','THIRD-PARTY-NOTICES.txt','.nojekyll','source/'+NAME+'-demo-source.zip'}|{'art/'+n for n in art}
    actual={p.relative_to(web).as_posix() for p in web.rglob('*') if p.is_file()}
    need(actual==permitted,'Unexpected or missing site file: '+str(sorted(actual^permitted)[:4]))
    need((web/'social.png').stat().st_size<1000000,'Check social preview size')
    need(not any(p.is_symlink() for p in web.rglob('*')),'Links cannot ship with this site')
    print(f'{len(src)} original files verified. {len(public_src)} source files in the tour bundle. {len(actual)} public site files.')
    print('Standalone',digest(dest/'index.html'))
    print('Tour source',digest(web/'source'/(NAME+'-demo-source.zip')))
if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('release',type=Path);ap.add_argument('preview',type=Path)
    args=ap.parse_args()
    finalize(args.release,args.preview)
