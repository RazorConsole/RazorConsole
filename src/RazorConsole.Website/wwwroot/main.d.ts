/**
 * WASM exports from the C# runtime
 */
export interface WasmExports {
	Registry: {
		HandleTerminalInput: (elementId: string, data: string) => Promise<void>;
		QueryDiagnostics: (elementId: string, method: string, parameters: string | null) => Promise<string | null>;
		Screenshot: (elementId: string) => Promise<string | null>;
		UnregisterComponent: (elementId: string) => Promise<void>;
		RegisterComponent: (instanceId: string, componentId: string, cols: number, rows: number) => Promise<void>;
		HandleResize: (
			componentName: string,
			cols: number,
			rows: number
		) => void;
	};
}

/**
 * Creates the .NET runtime and returns the assembly exports.
 * This is the only exported function from main.js.
 */
export declare function createRuntimeAndGetExports(): Promise<WasmExports>;
