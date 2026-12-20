import extensionConfig from '../extension.json' with { type: 'json' };
import { connectorState } from './bridge';

export { connectToEsp32CubeMX, disconnectFromEsp32CubeMX } from './bridge';

export function activate(status?: 'onStartupFinished', arg?: string): void {
	void status;
	void arg;
}

export function showGuide(): void {
	const stateText = connectorState() === 'connected'
		? '当前已连接 ESP32CubeMX。'
		: connectorState() === 'waiting'
			? '当前正在等待 ESP32CubeMX。'
			: '当前未连接。';
	const message = [
		'ESP32CubeMX Connector：把嘉立创EDA专业版当前原理图同步到 ESP32CubeMX。',
		'',
		'首次准备：',
		'1. 在扩展管理器中选中 ESP32CubeMX Connector，打开“配置”，勾选“允许外部交互”。',
		'2. 在嘉立创EDA专业版中打开含 ESP32 的原理图工程。',
		'',
		'使用方法：',
		'1. 点顶部菜单 ESP32CubeMX Connector → “开始连接 ESP32CubeMX”。',
		'2. 打开 ESP32CubeMX，在欢迎页点“从嘉立创EDA导入”，或在工程里点“从嘉立创更新配置”。',
		'3. 软件会在点击时临时打开一个仅本机可访问的端口，插件自动接入并读取最新原理图。',
		'4. 在 ESP32CubeMX 的预览里检查识别结果，确认后创建或更新工程。',
		'',
		'插件只读取当前原理图，不会保存、修改或上传你的设计。不需要时点“断开连接”即可停止等待。',
		'要求嘉立创EDA专业版桌面客户端 v4.1.70 及以上。',
		'',
		`连接状态：${stateText}`,
		'',
		'ESP32CubeMX 下载：',
		'GitHub Releases: https://github.com/MYFSillyBa/esp32cubemx/releases/latest',
		'Gitee Releases: https://gitee.com/myfsillyb/esp32cubemx/releases',
		'安装包文件名：ESP32CubeMX-Setup.exe',
		'',
		`扩展版本：${extensionConfig.version}`,
	].join('\n');
	eda.sys_Dialog.showInformationMessage(message, 'ESP32CubeMX Connector 使用说明');
}
