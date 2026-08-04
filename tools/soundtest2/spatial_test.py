# -*- coding: utf-8 -*-
# Windows Sonic 空间音频 Python 验证（comtypes）
import ctypes
import math
import random
import sys
import time

from comtypes import GUID, COMMETHOD, HRESULT, IUnknown
from ctypes import POINTER, c_void_p, c_uint32, c_int, c_float, c_ushort, c_ulong, byref, sizeof, Structure, cast

IID_IMMDeviceEnumerator = GUID('{A95664D2-9614-4F35-A746-DE8DB63617E6}')
CLSID_MMDeviceEnumerator = GUID('{BCDE0395-E52F-467C-8E3D-C4579291692E}')
IID_ISpatialAudioClient = GUID('{BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F}')
IID_ISpatialAudioObjectRenderStream = GUID('{BAB5F473-B423-477B-85F5-B5A332A04153}')


class IMMDevice(IUnknown):
    _iid_ = GUID('{D666063F-1587-4E43-81F1-B948E807363F}')
    _methods_ = (
        COMMETHOD([], HRESULT, 'Activate', (['in'], POINTER(GUID), 'iid'), (['in'], c_uint32, 'clsCtx'), (['in'], c_void_p, 'params'), (['out'], POINTER(c_void_p), 'pv')),
    )


class IMMDeviceEnumerator(IUnknown):
    _iid_ = IID_IMMDeviceEnumerator
    _methods_ = (
        COMMETHOD([], HRESULT, 'EnumAudioEndpoints', (['in'], c_int, 'dataFlow'), (['in'], c_uint32, 'stateMask'), (['out'], POINTER(c_void_p), 'collection')),
        COMMETHOD([], HRESULT, 'GetDefaultAudioEndpoint', (['in'], c_int, 'dataFlow'), (['in'], c_int, 'role'), (['out'], POINTER(POINTER(IMMDevice)), 'device')),
    )


class ISpatialAudioClient(IUnknown):
    _iid_ = IID_ISpatialAudioClient
    _methods_ = (
        COMMETHOD([], HRESULT, 'GetStaticObjectPosition', (['in'], c_int, 'type'), (['out'], POINTER(c_float), 'x'), (['out'], POINTER(c_float), 'y'), (['out'], POINTER(c_float), 'z')),
        COMMETHOD([], HRESULT, 'GetNativeStaticObjectTypeMask', (['out'], POINTER(c_int), 'mask')),
        COMMETHOD([], HRESULT, 'GetMaxDynamicObjectCount', (['out'], POINTER(c_uint32), 'value')),
        COMMETHOD([], HRESULT, 'GetSupportedAudioObjectFormatEnumerator', (['out'], POINTER(c_void_p), 'enumerator')),
        COMMETHOD([], HRESULT, 'GetMaxFrameCount', (['in'], c_void_p, 'format'), (['out'], POINTER(c_uint32), 'count')),
        COMMETHOD([], HRESULT, 'IsAudioObjectFormatSupported', (['in'], c_void_p, 'format')),
        COMMETHOD([], HRESULT, 'IsSpatialAudioStreamAvailable', (['in'], POINTER(GUID), 'streamUuid'), (['in'], c_void_p, 'aux')),
        COMMETHOD([], HRESULT, 'ActivateSpatialAudioStream', (['in'], c_void_p, 'params'), (['in'], POINTER(GUID), 'riid'), (['out'], POINTER(c_void_p), 'stream')),
    )


class ISpatialAudioObjectRenderStreamBase(IUnknown):
    _iid_ = GUID('{FEAAF403-C1D8-450D-AA05-E0CCEE7502A8}')
    _methods_ = (
        COMMETHOD([], HRESULT, 'GetAvailableDynamicObjectCount', (['out'], POINTER(c_uint32), 'count')),
        COMMETHOD([], HRESULT, 'GetService', (['in'], POINTER(GUID), 'riid'), (['out'], POINTER(c_void_p), 'service')),
        COMMETHOD([], HRESULT, 'Start'),
        COMMETHOD([], HRESULT, 'Stop'),
        COMMETHOD([], HRESULT, 'Reset'),
        COMMETHOD([], HRESULT, 'BeginUpdatingAudioObjects', (['out'], POINTER(c_uint32), 'count'), (['out'], POINTER(c_uint32), 'frames')),
        COMMETHOD([], HRESULT, 'EndUpdatingAudioObjects'),
    )


class ISpatialAudioObject(IUnknown):
    _iid_ = GUID('{DDE28967-521B-46E5-8F00-BD6F2BC8AB1D}')
    _methods_ = (
        COMMETHOD([], HRESULT, 'GetBuffer', (['out'], POINTER(c_void_p), 'buffer'), (['out'], POINTER(c_uint32), 'bytes')),
        COMMETHOD([], HRESULT, 'SetEndOfStream', (['in'], c_uint32, 'frames')),
        COMMETHOD([], HRESULT, 'IsActive', (['out'], POINTER(c_int), 'active')),
        COMMETHOD([], HRESULT, 'GetAudioObjectType', (['out'], POINTER(c_int), 'type')),
        COMMETHOD([], HRESULT, 'SetPosition', (['in'], c_float, 'x'), (['in'], c_float, 'y'), (['in'], c_float, 'z')),
        COMMETHOD([], HRESULT, 'SetVolume', (['in'], c_float, 'vol')),
    )


class ISpatialAudioObjectRenderStream(ISpatialAudioObjectRenderStreamBase):
    _iid_ = IID_ISpatialAudioObjectRenderStream
    _methods_ = (
        COMMETHOD([], HRESULT, 'ActivateSpatialAudioObject', (['in'], c_int, 'type'), (['out'], POINTER(c_void_p), 'obj')),
    )


class ActParams(Structure):
    _fields_ = [
        ('ObjectFormat', c_void_p),
        ('StaticObjectTypeMask', c_int),
        ('MinDynamicObjectCount', c_uint32),
        ('MaxDynamicObjectCount', c_uint32),
        ('Category', c_int),
        ('EventHandle', c_void_p),
        ('NotifyObject', c_void_p),
    ]


class PropVariant(Structure):
    _fields_ = [
        ('vt', c_ushort),
        ('wReserved1', c_ushort),
        ('wReserved2', c_ushort),
        ('wReserved3', c_ushort),
        ('cbSize', c_ulong),
        ('pBlobData', c_void_p),
    ]


ole32 = ctypes.windll.ole32
ole32.CoInitializeEx(None, 0x2)

import comtypes

enumerator = comtypes.CoCreateInstance(CLSID_MMDeviceEnumerator, IMMDeviceEnumerator, clsctx=comtypes.CLSCTX_ALL)
print("MMDeviceEnumerator OK")

dev = enumerator.GetDefaultAudioEndpoint(0, 1)
print(f"GetDefaultAudioEndpoint OK dev={dev}")

spaPtr = dev.Activate(byref(IID_ISpatialAudioClient), comtypes.CLSCTX_ALL, None)
print(f"Activate ISpatialAudioClient OK spa={spaPtr}")
spa = cast(spaPtr, POINTER(ISpatialAudioClient))

maxObj = spa.GetMaxDynamicObjectCount()
print(f"MaxDynamicObjectCount: {maxObj}")
nativeMask = spa.GetNativeStaticObjectTypeMask()
print(f"NativeStaticObjectTypeMask: 0x{nativeMask & 0xFFFFFFFF:X}")


class Fmt(Structure):
    _fields_ = [('data', ctypes.c_byte * 40)]


fmt = Fmt()
fmt.data[0:2] = bytes([0xFE, 0xFF])
fmt.data[2:4] = bytes([1, 0])
fmt.data[4:8] = (48000).to_bytes(4, 'little')
fmt.data[8:12] = (192000).to_bytes(4, 'little')
fmt.data[12:14] = (4).to_bytes(2, 'little')
fmt.data[14:16] = (32).to_bytes(2, 'little')
fmt.data[16:18] = (22).to_bytes(2, 'little')
fmt.data[18:20] = (32).to_bytes(2, 'little')
fmt.data[20:24] = (0x4).to_bytes(4, 'little')
fmt.data[24:40] = bytes.fromhex('03000000 00001000 800000AA 00389B71')
fmtPtr = cast(byref(fmt), c_void_p)

# 组合实验：EventHandle / cbSize / 格式
evt = ctypes.windll.kernel32.CreateEventW(None, False, False, None)
print(f"EventHandle: {hex(evt)}")

# PCM16 简单 WAVEFORMATEX（18 字节）
class Fmt16(Structure):
    _fields_ = [('data', ctypes.c_byte * 18)]
fmt16 = Fmt16()
fmt16.data[0:2] = (1).to_bytes(2, 'little')       # PCM
fmt16.data[2:4] = (1).to_bytes(2, 'little')       # mono
fmt16.data[4:8] = (48000).to_bytes(4, 'little')
fmt16.data[8:12] = (96000).to_bytes(4, 'little')
fmt16.data[12:14] = (2).to_bytes(2, 'little')
fmt16.data[14:16] = (16).to_bytes(2, 'little')
fmt16Ptr = cast(byref(fmt16), c_void_p)

combos = []
for fmt_use in [fmtPtr, fmt16Ptr]:
    for ev in [evt, None]:
        for cbsize in [40]:
            for cat in [4, 6]:
                combos.append((fmt_use, ev, cbsize, cat))

stream = None
for fmt_use, ev, cbsize, cat in combos:
    act = ActParams(ObjectFormat=fmt_use.value, StaticObjectTypeMask=0, MinDynamicObjectCount=1,
                    MaxDynamicObjectCount=32, Category=cat, EventHandle=ev, NotifyObject=None)
    pv = PropVariant(vt=0x41, cbSize=cbsize, pBlobData=cast(byref(act), c_void_p).value)
    try:
        streamPtr = spa.ActivateSpatialAudioStream(byref(pv), byref(IID_ISpatialAudioObjectRenderStream))
        print(f"OK: fmt={'ext' if fmt_use == fmtPtr else 'pcm16'} evt={bool(ev)} cb={cbsize} cat={cat}")
        stream = cast(streamPtr, POINTER(ISpatialAudioObjectRenderStream))
        stream.Start()
        print("stream.Start OK")
        time.sleep(0.2)
        break
    except Exception as ex:
        print(f"FAIL: fmt={'ext' if fmt_use == fmtPtr else 'pcm16'} evt={bool(ev)} cb={cbsize} cat={cat}")

if stream is None:
    print("全部失败")
    sys.exit(1)

SR = 48000
N = int(SR * 0.5)
rnd = random.Random(3)
pcm = []
for i in range(N):
    t = i / SR
    env = min(t / 0.004, 1.0) * math.exp(-t * 5.5)
    pcm.append((rnd.random() * 2 - 1) * env * 0.85)


def play_ping(az_deg, dist, vol):
    rad = math.radians(az_deg)
    x = math.sin(rad) * dist
    z = math.cos(rad) * dist
    avail, frames = stream.BeginUpdatingAudioObjects()
    print(f"    avail={avail} frames={frames}")
    objPtr = stream.ActivateSpatialAudioObject(1)
    print(f"    objPtr={objPtr}")
    obj = cast(objPtr, POINTER(ISpatialAudioObject))
    obj.SetPosition(x, 0.0, z)
    obj.SetVolume(vol)
    buf, bufLen = obj.GetBuffer()
    max_frames = bufLen // 4
    n = min(N, max_frames)
    arr = (ctypes.c_float * n)()
    for i in range(n):
        arr[i] = pcm[i]
    ctypes.memmove(buf, byref(arr), n * 4)
    obj.SetEndOfStream(n)
    obj.Release()
    stream.EndUpdatingAudioObjects()
    time.sleep(0.3)
    print(f"  play az={az_deg} dist={dist} frames={n} vol={vol}")


for name, az, dist, vol in [("right", 90, 6, 0.9), ("left", 270, 6, 0.9), ("front", 0, 6, 0.9),
                            ("back", 180, 6, 0.9), ("front-right", 45, 6, 0.9),
                            ("near", 0, 3, 1.0), ("far", 0, 15, 0.3)]:
    play_ping(az, dist, vol)
    time.sleep(0.5)

stream.Stop()
print("DONE")
