export type DrnStorageRead<T> = { status: 'ok'; value: T } | { status: 'missing' | 'invalid' | 'unavailable' };

export interface IDrnStorageArea {
    /** Parse JSON and check its runtime shape before exposing a typed value. */
    get<T>(key: string, validate: (value: unknown) => value is T): DrnStorageRead<T>;
    /** Uses JSON.stringify semantics. Returns false on serialization or storage failure. */
    set(key: string, value: unknown): boolean;
    /** Missing keys return null. Inaccessible storage returns undefined. */
    getRaw(key: string): string | null | undefined;
    setRaw(key: string, value: string): boolean;
    /** Presence is independent of JSON validity. Undefined means storage was inaccessible. */
    has(key: string): boolean | undefined;
    remove(key: string): boolean;
}

export interface IDrnStorageManager {
    readonly local: IDrnStorageArea;
    readonly session: IDrnStorageArea;
}
