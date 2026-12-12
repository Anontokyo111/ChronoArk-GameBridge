"""Local Cubism worker. The window owns the shared frame, not the game connection."""
import ctypes as ct
import json
import math
import mmap
from pathlib import Path
import struct
import sys
import threading
import time

import os
W, H = 384, 512
SIZE = W * H * 4
FACES = {'happy':'开心兴奋', 'worried':'流汗', 'confused':'问号', 'confident':'星星眼'}
EMOTES = {'surprise':'感叹号', 'defeat':'悲伤', 'celebrate':'情绪花花'}


def mix_pose(pose, state, t, age, dt):
    """Hold gaze between glances. Ease slower facial controls independently of frame rate."""
    samples = state.get("lips", ())
    pos = max(0., age * 30)
    i = int(pos)
    mouth = 0.
    if i < len(samples):
        next_sample = samples[i+1] if i+1 < len(samples) else 0
        mouth = (samples[i] + (next_sample-samples[i])*(pos-i)) / 100
    face = state.get("expression", "idle")
    phase = t % 13.7
    glance = -.31 if phase<3 else .13 if phase<4.7 else 0 if phase<9 else -.17 if phase<11 else .26
    target = dict(gaze=glance*(.15 if i<len(samples) else 1) + (.32 if face=="thinking" else 0),
                  up={"thinking":.41,"worried":-.20}.get(face,0) + .08*math.sin(.89*t),
                  smile={"happy":1,"worried":-.8,"confused":-.45}.get(face,.1),
                  lean={"thinking":-4,"confused":5,"worried":-3}.get(face,0),
                  cheek=.6 if face=="happy" else 0, mouth=mouth)
    for key,value in target.items():
        rate = 36 if key=="mouth" else 13 if key in ("gaze","up") else 7
        current = pose.get(key,0)
        pose[key] = current+(value-current)*(1-math.exp(-rate*max(0,min(dt,.25))))


def animate(model, role, params, state, t, age, pose):
    sin, pi = math.sin, math.pi
    motion = state.get('motion', 'idle')
    face = state.get('expression', 'idle')
    pulse = sin(pi * min(1, age / 2.25))
    tilt = {'shake': 6*sin(age*13), 'tilt': -8, 'defeat': -6,
            'wave': 4*sin(age*9), 'celebrate': 5*sin(age*8)}.get(motion, 0) * pulse
    lift = {'celebrate': .21*abs(sin(5*age)), 'surprise': .13,
            'bow': -.055, 'nod': -.035*abs(sin(5*age)), 'defeat': -.045}.get(motion, 0)*pulse
    blink = min(1, 9*min(abs(t%15.3-stamp) for stamp in (2.2,6.9,7.24,11.65)))
    breath = sin(2.17*t+.23*sin(.68*t))
    if motion in ('bow','defeat'):
        blink *= 1-pulse
    gpt = role == 'gpt'
    model.SetScale((.86 if gpt else 1.00) * (1+.006*breath))
    if role == "custom":
        model.SetOffset(0, lift)
    else:
        model.SetOffset(-.035 if gpt else -.135, (-.19 if gpt else -.27) + lift)
    model.Rotate(tilt * .4)
    values = dict(ParamEyeLOpen=blink, ParamEyeROpen=blink, ParamMouthOpenY=pose["mouth"],
        ParamMouthForm=pose["smile"],
        ParamBodyAngleZ=tilt, ParamAngleZ=tilt+pose["lean"], ParamAngleY=lift*110+pose["up"]*5,
        ParamAngleX=pose["gaze"]*9,
        ParamEyeBallX=pose["gaze"], ParamEyeBallY=pose["up"],
        ParamDragonAhoge=.6*sin(t*3.2), ParamDragonTailBase=.77*sin(t*2),
        ParamDragonMouseX=.45*sin(t*1.7), ParamDragonKeyIndex=max(0,sin(t*9)) if face=='thinking' else 0,
        ParamBreath=.5+.46*breath, ParamCheek=pose["cheek"])
    for name, value in values.items():
        if name in params:
            model.SetParamById(name, value)


def run(role, tag, snapshot=None):
    if os.environ.get('GB_CUBISM_LIB'):
        sys.path.insert(0, os.environ['GB_CUBISM_LIB'])
    import glfw
    import live2d as lib
    path = Path(os.environ['GB_MODEL_'+role.upper()]).resolve(strict=True)
    definition = json.loads(path.read_text(encoding='utf-8-sig'))
    refs = definition['FileReferences']
    resources = [refs['Moc'], *refs['Textures']]
    resources.extend(refs[k] for k in ('Physics','Pose','DisplayInfo','UserData') if k in refs)
    entries = list(refs.get('Expressions',[]))
    for group in refs.get('Motions',{}).values():
        entries.extend(group)
    resources.extend(entry[k] for entry in entries for k in ('File','Sound') if k in entry)
    for rel in resources:
        if Path(rel).anchor or not (path.parent/rel).resolve().is_relative_to(path.parent):
            raise ValueError("Resources must be local to the model directory")
        if not (path.parent/rel).is_file():
            raise FileNotFoundError(rel)
    if not glfw.init():
        raise RuntimeError('GLFW unavailable')
    glfw.window_hint(glfw.VISIBLE, 0)
    glfw.window_hint(glfw.ALPHA_BITS, 8)
    window = glfw.create_window(W, H, 'Companion', None, None)
    if not window:
        raise RuntimeError('OpenGL unavailable')
    glfw.make_context_current(window)
    gl = ct.windll.opengl32
    lib.enableLog(False)
    lib.init()
    lib.glInit()
    model = lib.Model()
    model.LoadModelJson(str(path))
    model.Resize(W,H)
    params = set(model.GetParamIds())
    if not params:
        raise ValueError('Empty model')
    expressions = {x['Name'] for x in refs.get('Expressions',[])}
    gl.glViewport(0,0,W,H)
    buf = ct.create_string_buffer(SIZE)
    shared = mmap.mmap(-1, SIZE+8, tagname=tag)
    done = threading.Event()
    pending = [({},time.monotonic())]
    def reader():
        try:
            for line in sys.stdin:
                pending[0] = (json.loads(line), time.monotonic())
        finally:
            done.set()
    if snapshot is None:
        threading.Thread(target=reader,daemon=True).start()
    else:
        pending[0]=(snapshot,time.monotonic()-.65)
    seq = 0
    last = None
    pose = {}
    start = previous = time.monotonic()
    while not done.is_set():
        now = time.monotonic()
        state, stamp = pending[0]
        age = now-stamp
        if age > state.get('duration',4):
            state = {}
        emote = EMOTES.get(state.get('motion'), FACES.get(state.get('expression')))
        if last != emote and expressions:
            model.ResetExpressions()
            if emote in expressions:
                model.SetExpression(emote)
        last = emote
        lib.clearBuffer()
        model.Update()
        mix_pose(pose, state, now-start, age, now-previous)
        previous = now
        animate(model, role, params, state, now-start, age, pose)
        model.Draw()
        gl.glReadPixels(0,0,W,H,0x80E1,0x1401,buf)
        seq += 2
        struct.pack_into('<I',shared,0,seq-1)
        shared[8:] = buf.raw
        struct.pack_into('<I',shared,0,seq)
        if snapshot is not None and seq>=24:
            Path(tag+'.raw').write_bytes(buf.raw)
            break
        fps = 30 if state else 15
        done.wait(max(.001, 1/fps - (time.monotonic()-now)))
    shared.close()
    del model
    lib.dispose()
    glfw.terminate()


if __name__ == '__main__':
    run(sys.argv[1],sys.argv[2],json.loads(sys.argv[3]) if len(sys.argv)>3 else None)
