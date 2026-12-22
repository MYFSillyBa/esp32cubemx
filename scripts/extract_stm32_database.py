#!/usr/bin/env python3
"""Build the embedded STM32F407VG database from a local STM32CubeMX installation.

Sources (read-only):
  <CubeMX>/db/mcu/STM32F407V(E-G)Tx.xml
  <CubeMX>/db/mcu/IP/GPIO-STM32F417_gpio_v1_0_Modes.xml

Only the functions supported by the first STM32 workspace are emitted:
GPIO, UART/USART TX/RX, I2C SCL/SDA, SPI SCK/MISO/MOSI, TIM outputs and ADC1 inputs.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import xml.etree.ElementTree as ET
from pathlib import Path

FILTER = re.compile(
    r"^(?:USART\d+|UART\d+)_(?:TX|RX)$|"
    r"^I2C\d+_(?:SCL|SDA)$|"
    r"^SPI\d+_(?:SCK|MISO|MOSI)$|"
    r"^TIM\d+_CH\d+$|"
    r"^ADC1_IN\d+$"
)


def local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def child_elements(node, name: str):
    return [child for child in node if local_name(child.tag) == name]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--cubemx", default=r"C:\Program Files\STMicroelectronics\STM32Cube\STM32CubeMX")
    parser.add_argument("--output", default=str(Path(__file__).resolve().parents[1] / "src" / "ESP32CubeMX.Core" / "Database" / "stm32f407vg.json"))
    args = parser.parse_args()
    cube = Path(args.cubemx)
    mcu_path = cube / "db" / "mcu" / "STM32F407V(E-G)Tx.xml"
    gpio_path = cube / "db" / "mcu" / "IP" / "GPIO-STM32F417_gpio_v1_0_Modes.xml"
    raw = mcu_path.read_bytes()
    mcu = ET.fromstring(raw)
    modes = ET.parse(gpio_path).getroot()
    gpio_modes = {}
    for pin in modes.iter():
        if local_name(pin.tag) != "GPIO_Pin":
            continue
        sigs = {}
        for sig in child_elements(pin, "PinSignal"):
            values = [x.text for x in sig.iter() if local_name(x.tag) == "PossibleValue" and x.text and x.text.startswith("GPIO_AF")]
            if values:
                match = re.search(r"GPIO_AF(\d+)_", values[0])
                if match:
                    sigs[sig.attrib["Name"]] = int(match.group(1))
        gpio_modes[pin.attrib["Name"]] = sigs

    pins = []
    io_count = 0
    for node in child_elements(mcu, "Pin"):
        name = node.attrib["Name"]
        kind = node.attrib.get("Type", "")
        number = int(node.attrib["Position"])
        signals = []
        seen = set()
        for sig in child_elements(node, "Signal"):
            signal_name = sig.attrib.get("Name", "")
            if not FILTER.match(signal_name) or signal_name in seen:
                continue
            if signal_name.startswith("ADC") and not signal_name.startswith("ADC1_"):
                continue
            seen.add(signal_name)
            signals.append({"name": signal_name, "af": gpio_modes.get(name, {}).get(signal_name, 0)})
        # Preserve a stable, readable ordering: peripherals first, analog last.
        signals.sort(key=lambda s: (s["name"].startswith("ADC"), s["name"]))
        port = ""
        bit = 0
        match = re.match(r"^P([A-K])(\d+)", name)
        if match:
            port = match.group(1)
            bit = int(match.group(2))
        if kind == "I/O":
            io_count += 1
        pins.append({
            "number": number, "name": name, "type": kind, "port": port, "bit": bit,
            "signals": signals,
        })
    pins.sort(key=lambda p: p["number"])
    flashes = [int(x.text) for x in child_elements(mcu, "Flash") if x.text]
    data = {
        "id": "stm32f407vg",
        "name": "STM32F407VGT6",
        "referenceName": mcu.attrib.get("RefName", ""),
        "family": mcu.attrib.get("Family", ""),
        "line": mcu.attrib.get("Line", ""),
        "package": mcu.attrib.get("Package", ""),
        "core": (child_elements(mcu, "Core")[0].text or "").strip(),
        "flashKb": max(flashes),
        "ramKb": 128,
        "ccmRamKb": 64,
        "maxCpuMHz": int((child_elements(mcu, "Frequency")[0].text or "168").strip()),
        "source": "STM32CubeMX DB V3.0 (STM32F407V(E-G)Tx.xml + GPIO-STM32F417_gpio_v1_0_Modes.xml)",
        "sourceSha256": hashlib.sha256(raw).hexdigest(),
        "pins": pins,
    }
    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"{output}: {len(pins)} pins, {io_count} I/O, {sum(len(p['signals']) for p in pins)} supported functions")


if __name__ == "__main__":
    main()
