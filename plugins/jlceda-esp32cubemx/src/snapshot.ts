export const SNAPSHOT_SCHEMA = 'esp32cubemx.jlceda-snapshot/1';

export interface SchematicPin {
	number: string;
	name: string;
	net: string;
}

export interface SchematicComponent {
	reference: string;
	name: string;
	footprint: string;
	value: string;
	deviceName: string;
	description: string;
	attributes: Record<string, string>;
	pins: SchematicPin[];
}

export interface SchematicNet {
	name: string;
	nodes: string[];
}

export interface SchematicSnapshot {
	schema: string;
	source: {
		application: string;
		clientVersion: string;
		projectId: string;
		projectName: string;
		schematicUuid?: string;
		capturedAt: string;
	};
	components: SchematicComponent[];
	nets: SchematicNet[];
}

interface RawPinInfo {
	name?: unknown;
	number?: unknown;
	net?: unknown;
}

interface RawComponent {
	props?: Record<string, unknown>;
	pinInfoMap?: Record<string, RawPinInfo> | Array<RawPinInfo>;
}

interface RawNetlist {
	projectId?: unknown;
	components?: Record<string, RawComponent> | RawComponent[];
}

const ignoredAttributeSuffixes = [
	'3D Model',
	'Sim Model',
	'NGspice Model',
	'NGSPICE Model',
	'NGSpice Model',
];

function asString(value: unknown): string {
	if (typeof value === 'string')
		return value.trim();
	if (typeof value === 'number' && Number.isFinite(value))
		return String(value);
	return '';
}

function isPlaceholder(value: string): boolean {
	return value.includes('{') || value.includes('}');
}

async function getActiveProject(): Promise<{
	projectId: string;
	projectName: string;
	schematicUuid: string;
}> {
	let project: any;
	try {
		project = await (eda as any).dmt_Project.getCurrentProjectInfo();
	}
	catch {
		project = undefined;
	}
	const data = Array.isArray(project?.data) ? project.data : [];
	let schematicUuid = '';
	for (const board of data) {
		const candidate = asString(board?.schematic?.uuid);
		if (candidate) {
			schematicUuid = candidate;
			break;
		}
	}
	const name = asString(project?.friendlyName) || asString(project?.name).replace(/^\//, '');
	return {
		projectId: asString(project?.uuid),
		projectName: name,
		schematicUuid,
	};
}

function getClientVersion(): string {
	try {
		return asString((eda as any).sys_Environment.getEditorCurrentVersion());
	}
	catch {
		return '';
	}
}

function getAttributeCopy(props: Record<string, unknown>): Record<string, string> {
	const attributes: Record<string, string> = {};
	for (const [key, value] of Object.entries(props)) {
		if (ignoredAttributeSuffixes.some(suffix => key.toLowerCase().includes(suffix.toLowerCase())))
			continue;
		if (key === 'Device' || key === 'Symbol' || key === 'Footprint' || key === 'Unique ID' || key === 'Group ID' || key === 'Channel ID' || key === 'Reuse Block')
			continue;
		const text = asString(value);
		if (text === '' || text.length > 240)
			continue;
		attributes[key] = text;
	}
	return attributes;
}

function componentDisplayName(props: Record<string, unknown>, attributes: Record<string, string>): string {
	const candidates = [attributes['Manufacturer Part'], attributes['Supplier Part'], asString(props.Name), asString(props.Value), asString(props.DeviceName)]
		.filter(value => value && !isPlaceholder(value));
	if (candidates.length > 0)
		return candidates[0];
	const fallback = [asString(props.DeviceName), asString(props.Value), asString(props.Name)].find(Boolean);
	return fallback || '未命名器件';
}

function arrangePins(pinInfoMap: Record<string, RawPinInfo> | Array<RawPinInfo> | undefined): SchematicPin[] {
	if (!pinInfoMap)
		return [];
	const entries = Array.isArray(pinInfoMap)
		? pinInfoMap.map((pin, index) => ({ key: String(index), pin }))
		: Object.entries(pinInfoMap).map(([key, pin]) => ({ key, pin }));
	return entries
		.map(({ key, pin }) => {
			const number = asString(pin?.number) || key;
			const name = asString(pin?.name) || number;
			const net = asString(pin?.net);
			return { number, name, net };
		})
		.filter(pin => pin.number !== '')
		.sort((left, right) => left.number.localeCompare(right.number, undefined, { numeric: true, sensitivity: 'base' }));
}

function normalizeComponents(rawNetlist: RawNetlist): { components: SchematicComponent[]; nets: SchematicNet[] } {
	const rawComponents = Array.isArray(rawNetlist.components)
		? rawNetlist.components
		: Object.values(rawNetlist.components || {});
	const components: SchematicComponent[] = [];
	const netMap = new Map<string, Set<string>>();

	for (const rawComponent of rawComponents) {
		const props = rawComponent?.props || {};
		const reference = asString(props.Designator);
		if (!reference)
			continue;
		const attributes = getAttributeCopy(props);
		const pins = arrangePins(rawComponent.pinInfoMap);
		components.push({
			reference,
			name: componentDisplayName(props, attributes),
			footprint: asString(props.FootprintName),
			value: asString(props.Value),
			deviceName: asString(props.DeviceName),
			description: asString(props.Description),
			attributes,
			pins,
		});
		for (const pin of pins) {
			if (!pin.net)
				continue;
			let nodes = netMap.get(pin.net);
			if (!nodes) {
				nodes = new Set<string>();
				netMap.set(pin.net, nodes);
			}
			nodes.add(`${reference}.${pin.number}`);
		}
	}

	components.sort((left, right) => left.reference.localeCompare(right.reference, undefined, { numeric: true, sensitivity: 'base' }));
	const nets: SchematicNet[] = [...netMap.entries()]
		.map(([name, nodes]) => ({ name, nodes: [...nodes].sort() }))
		.sort((left, right) => left.name.localeCompare(right.name));
	return { components, nets };
}

function tryParseNetlist(text: unknown): RawNetlist | undefined {
	if (typeof text !== 'string' || !text.trim())
		return undefined;
	try {
		const parsed = JSON.parse(text);
		return parsed && typeof parsed === 'object' ? parsed as RawNetlist : undefined;
	}
	catch {
		return undefined;
	}
}

function countComponents(netlist: RawNetlist | undefined): number {
	if (!netlist?.components)
		return 0;
	return Array.isArray(netlist.components) ? netlist.components.length : Object.keys(netlist.components).length;
}

async function readRawNetlist(): Promise<RawNetlist> {
	let netlist = tryParseNetlist(await eda.sch_Netlist.getNetlist());
	if (netlist && countComponents(netlist) > 0)
		return netlist;

	// Old projects can be opened without an active schematic page. Activate the
	// first page in the editor so the netlist API can return its contents.
	let pages: Array<{ uuid: string }> = [];
	try {
		pages = await eda.dmt_Schematic.getAllSchematicPagesInfo() || [];
	}
	catch {
		pages = [];
	}
	if (pages.length > 0) {
		try {
			await eda.dmt_EditorControl.openDocument(pages[0].uuid);
			await new Promise(resolve => setTimeout(resolve, 250));
		}
		catch {
			// The retry below reports a useful error if the page cannot be loaded.
		}
		netlist = tryParseNetlist(await eda.sch_Netlist.getNetlist());
	}
	if (!netlist)
		throw new Error('无法读取当前原理图网表。请确认嘉立创EDA专业版中打开了一个原理图工程。');
	return netlist;
}

export async function buildSchematicSnapshot(): Promise<SchematicSnapshot> {
	const rawNetlist = await readRawNetlist();
	const project = await getActiveProject();
	const { components, nets } = normalizeComponents(rawNetlist);
	return {
		schema: SNAPSHOT_SCHEMA,
		source: {
			application: 'JLCEDA Pro',
			clientVersion: getClientVersion(),
			projectId: asString(rawNetlist.projectId) || project.projectId,
			projectName: project.projectName,
			...(project.schematicUuid ? { schematicUuid: project.schematicUuid } : {}),
			capturedAt: new Date().toISOString(),
		},
		components,
		nets,
	};
}
