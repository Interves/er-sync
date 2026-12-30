"""Developer smoke test helper, only for the isolated test AVD."""
from pathlib import Path
import os,subprocess,sys,time,re,xml.etree.ElementTree as ET
sdk=os.environ.get('ANDROID_HOME') or os.environ.get('ANDROID_SDK_ROOT')
adb=str(Path(sdk,'platform-tools','adb.exe')) if sdk else 'adb'
target=[adb,'-s','emulator-5592']
for key in sys.argv[1:]:
    if key.startswith('tap:') or key=='show':
        subprocess.check_call(target+['shell','uiautomator','dump','/data/local/tmp/berry.xml'],stdout=subprocess.DEVNULL)
        tree=ET.fromstring(subprocess.check_output(target+['exec-out','cat','/data/local/tmp/berry.xml']))
        for el in tree.iter('node'):
            if el.get('password')=='true':continue
            label=el.get('text') or el.get('content-desc')
            if not label: continue
            x,y,x2,y2=map(int,re.findall('[0-9]+',el.get('bounds')))
            at=[str((x+x2)//2),str((y+y2)//2)]
            if key=='show':print(','.join(at),('code lengths '+str(list(map(len,label.split('|'))))) if '|' in label or el.get('class')=='android.widget.EditText' else label)
            elif key[4:].lower() in label.lower():
                subprocess.check_call(target+['shell','input','tap',*at]); break
        else:
            if key!='show':sys.exit('Missing: '+key)
    elif key.startswith('wait:'):
        time.sleep(float(key[5:]))
    elif key.startswith('snap:'):
        Path('.build',key[5:]+'.png').write_bytes(subprocess.check_output(target+['exec-out','screencap','-p']))
    elif ',' in key:
        subprocess.run(target+['shell','input','tap',*key.split(',')],check=True)
    else:
        subprocess.run(target+['shell','input','keyevent',key],check=True)
    time.sleep(.35)
