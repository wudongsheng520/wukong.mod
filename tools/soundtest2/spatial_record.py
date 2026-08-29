# -*- coding: utf-8 -*-
# WASAPI Loopback 录音（独立进程，捕获系统输出）
# 用法: python spatial_record.py <输出wav路径> <录音秒数>
import ctypes
import struct
import sys
import time

from comtypes import GUID, COMMETHOD, HRESULT, IUnknown, CoCreateInstance
from ctypes import POINTER, c_void_p, c_uint32, c_uint64, c_int, c_longlong, c_ushort, byref, sizeof, Structure, cast

IID_IMMDeviceEnumerator = GUID('{A95664D2-9614-4F35-A746-DE8DB63617E6}')
CLSID_MMDeviceEnumerator = GUID('{BCDE0395-E52F-467C-8E3D-C4579291692E}')
IID_IAudioClient = GUID('{1CB9AD4C-DBFA-4C32-B178-C2F568A703B2}')
IID_IAudioCaptureClient = GUID('{C8ADBD64-E71E-48A0-A4DE-185C395CD317}')

AUDCLNT_SHAREMODE_SHARED = 0
AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000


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


class IAudioClient(IUnknown):
    _iid_ = IID_IAudioClient
    _methods_ = (
        COMMETHOD([], HRESULT, 'Initialize', (['in'], c_int, 'shareMode'), (['in'], c_uint32, 'streamFlags'), (['in'], c_longlong, 'hnsBufferDuration'), (['in'], c_longlong, 'hnsPeriodicity'), (['in'], c_void_p, 'pFormat'), (['in'], c_void_p, 'audioSessionGuid')),
        COMMETHOD([], HRESULT, 'GetBufferSize', (['out'], POINTER(c_uint32), 'numFrames')),
        COMMETHOD([], HRESULT, 'GetStreamLatency', (['out'], POINTER(c_longlong), 'latency')),
        COMMETHOD([], HRESULT, 'GetCurrentPadding', (['out'], POINTER(c_uint32), 'numFrames')),
        COMMETHOD([], HRESULT, 'GetMixFormat', (['out'], POINTER(c_void_p), 'ppDeviceFormat')),
        COMMETHOD([], HRESULT, 'GetDevicePeriod', (['out'], POINTER(c_longlong), 'defaultPeriod'), (['out'], POINTER(c_longlong), 'minimumPeriod')),
        COMMETHOD([], HRESULT, 'Start'),
        COMMETHOD([], HRESULT, 'Stop'),
        COMMETHOD([], HRESULT, 'Reset'),
        COMMETHOD([], HRESULT, 'SetEventHandle', (['in'], c_void_p, 'eventHandle')),
        COMMETHOD([], HRESULT, 'GetService', (['in'], POINTER(GUID), 'riid'), (['out'], POINTER(c_void_p), 'ppv')),
    )


class IAudioCaptureClient(IUnknown):
    _iid_ = IID_IAudioCaptureClient
    _methods_ = (
        COMMETHOD([], HRESULT, 'GetBuffer', (['out'], POINTER(c_void_p), 'data'), (['out'], POINTER(c_uint32), 'frames'), (['out'], POINTER(c_uint32), 'flags'), (['out'], POINTER(c_uint64), 'devPos'), (['out'], POINTER(c_uint64), 'qpc')),
        COMMETHOD([], HRESULT, 'ReleaseBuffer', (['in'], c_uint32, 'frames')),
        COMMETHOD([], HRESULT, 'GetNextPacketSize', (['out'], POINTER(c_uint32), 'frames')),
    )


def main():
    out_path = sys.argv[1] if len(sys.argv) > 1 else "capture.wav"
    seconds = float(sys.argv[2]) if len(sys.argv) > 2 else 15.0

    ole32 = ctypes.windll.ole32
    ole32.CoInitializeEx(None, 0x2)
    import comtypes

    enumerator = CoCreateInstance(CLSID_MMDeviceEnumerator, IMMDeviceEnumerator, clsctx=comtypes.CLSCTX_ALL)
    dev = enumerator.GetDefaultAudioEndpoint(0, 1)
    acPtr = dev.Activate(byref(IID_IAudioClient), comtypes.CLSCTX_ALL, None)
    ac = cast(acPtr, POINTER(IAudioClient))

    mixFmtPtr = ac.GetMixFormat()
    # WAVEFORMATEX: tag(2) ch(2) rate(4) avg(4) align(2) bits(2) [cbSize(2)]
    wfmt = ctypes.string_at(mixFmtPtr, 40)
    tag = struct.unpack_from('<H', wfmt, 0)[0]
    ch = struct.unpack_from('<H', wfmt, 2)[0]
    rate = struct.unpack_from('<I', wfmt, 4)[0]
    bits = struct.unpack_from('<H', wfmt, 14)[0]
    align = struct.unpack_from('<H', wfmt, 12)[0]
    print(f"mix format: tag={tag} ch={ch} rate={rate} bits={bits} align={align}")

    hr = ac.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 0, 0, None, None)
    print(f"Initialize: 0x{hr & 0xFFFFFFFF:08X}")
    if hr < 0:
        return

    capPtr = ac.GetService(byref(IID_IAudioCaptureClient))
    cap = cast(capPtr, POINTER(IAudioCaptureClient))

    # wav 头（PCM 16bit 或 float32）
    bytes_per_sample = bits // 8
    block_align = ch * bytes_per_sample

    frames_written = 0
    pcm = bytearray()
    ac.Start()
    print("录音中...")
    t0 = time.time()
    while time.time() - t0 < seconds:
        while True:
            pkt = c_uint32(0)
            hr = cap.GetNextPacketSize(pkt)
            if hr < 0 or pkt.value == 0:
                break
            data = c_void_p()
            frames = c_uint32(0)
            flags = c_uint32(0)
            hr = cap.GetBuffer(data, frames, flags, None, None)
            if hr < 0:
                break
            nbytes = frames.value * block_align
            pcm += ctypes.string_at(data.value, nbytes)
            frames_written += frames.value
            cap.ReleaseBuffer(frames.value)
        time.sleep(0.01)
    ac.Stop()

    total = len(pcm) // block_align
    print(f"共录 {total} 帧 ({total / rate:.2f}s)")

    # 写 wav（用 float32 或 16bit，按格式）
    if bits == 32:
        fmt_tag = 3  # IEEE_FLOAT
        wav_bits = 32
    else:
        fmt_tag = 1
        wav_bits = 16
    with open(out_path, 'wb') as f:
        f.write(b'RIFF')
        f.write(struct.pack('<I', 36 + len(pcm)))
        f.write(b'WAVE')
        f.write(b'fmt ')
        f.write(struct.pack('<IHHIIHH', 16, fmt_tag, ch, rate, rate * block_align, block_align, wav_bits))
        f.write(b'data')
        f.write(struct.pack('<I', len(pcm)))
        f.write(pcm)
    print(f"已保存: {out_path}")


if __name__ == '__main__':
    main()
