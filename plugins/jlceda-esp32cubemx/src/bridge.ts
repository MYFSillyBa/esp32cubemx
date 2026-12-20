import { buildSchematicSnapshot } from './snapshot';

export const CONNECTOR_PORTS = Array.from({ length: 10 }, (_, index) => 41720 + index);
const BASE_PATH = '/esp32cubemx';
const SERVICE = 'esp32cubemx-connector';

type ConnectionState = 'idle' | 'waiting' | 'connected';

const runtime: { state: ConnectionState; generation: number } = { state: 'idle', generation: 0 };

function isRunning(run: number): boolean {
	return run === runtime.generation && runtime.state !== 'idle';
}

function sleep(ms: number): Promise<void> {
	return new Promise(resolve => setTimeout(resolve, ms));
}

function toast(message: string): void {
	try {
		eda.sys_ToastMessage.showMessage(message, undefined, 4);
	}
	catch {
		// Toast is a convenience only; the bridge loop must not fail because of it.
	}
}

function request(url: string, method: 'GET' | 'POST', data?: string): Promise<Response> {
	// Keep this a CORS-simple request (default text/plain body). The local server parses the
	// chunked request body and does not need an application/json content type.
	return eda.sys_ClientUrl.request(url, method, data);
}

async function findServer(): Promise<string | undefined> {
	for (const port of CONNECTOR_PORTS) {
		try {
			const response = await request(`http://127.0.0.1:${port}${BASE_PATH}/ping`, 'GET');
			if (!response.ok)
				continue;
			const info = await response.json() as { service?: string; protocol?: number };
			if (info.service === SERVICE && info.protocol === 1)
				return `http://127.0.0.1:${port}${BASE_PATH}`;
		}
		catch {
			// No listener on this port. Continue scanning the small local range.
		}
	}
	return undefined;
}

async function runBridge(run: number): Promise<void> {
	const startedAt = Date.now();
	let explained = false;
	while (isRunning(run)) {
		const base = await findServer();
		if (!isRunning(run))
			return;
		if (!base) {
			runtime.state = 'waiting';
			if (!explained && Date.now() - startedAt > 8000) {
				explained = true;
				toast('仍在等待 ESP32CubeMX。请确认已开启扩展的“允许外部交互”权限，并在软件中点“从嘉立创更新配置”。');
			}
			await sleep(650);
			continue;
		}

		runtime.state = 'connected';
		toast('ESP32CubeMX Connector 已连接 ESP32CubeMX。请在软件里读取最新原理图。');
		let connectionBroken = false;
		while (isRunning(run)) {
			try {
				const response = await request(`${base}/poll`, 'GET');
				if (!response.ok) {
					connectionBroken = true;
					break;
				}
				const command = await response.json() as { command?: string; requestId?: string };
				if (command.command === 'read') {
					const snapshot = await buildSchematicSnapshot();
					const posted = await request(`${base}/snapshot?requestId=${encodeURIComponent(command.requestId ?? '')}`, 'POST', JSON.stringify(snapshot));
					if (!posted.ok) {
						connectionBroken = true;
						break;
					}
					toast('已读取当前原理图并发送给 ESP32CubeMX。');
				}
			}
			catch {
				connectionBroken = true;
				break;
			}
			await sleep(220);
		}
		if (!isRunning(run))
			return;
		runtime.state = 'waiting';
		if (connectionBroken)
			toast('与 ESP32CubeMX 的连接已结束，插件继续等待下一次更新。');
		await sleep(500);
	}
}

/**
 * Start waiting for ESP32CubeMX's temporary local endpoint. Nothing is opened by EasyEDA:
 * the plugin only performs outbound loopback requests and does so after the user selects this command.
 */
export function connectToEsp32CubeMX(): void {
	if (runtime.state !== 'idle') {
		toast(runtime.state === 'connected' ? '已连接 ESP32CubeMX。' : '正在等待 ESP32CubeMX 的连接。');
		return;
	}
	runtime.state = 'waiting';
	const run = ++runtime.generation;
	toast('ESP32CubeMX Connector 已启动。打开 ESP32CubeMX 并点击“从嘉立创更新配置”。');
	void runBridge(run);
}

export function disconnectFromEsp32CubeMX(): void {
	if (runtime.state === 'idle') {
		toast('ESP32CubeMX Connector 当前未连接。');
		return;
	}
	runtime.state = 'idle';
	runtime.generation++;
	toast('ESP32CubeMX Connector 已断开并停止等待。');
}

export function connectorState(): ConnectionState {
	return runtime.state;
}
