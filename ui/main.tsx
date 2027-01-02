import { memo, useEffect, useState, type ReactElement, type ReactNode } from "react"
import { createRoot } from "react-dom/client"
import { ArrowLeft, AppWindow, Contrast, Monitor, Moon, Mouse, Pause, Play, Power,
  RotateCcw, Settings2, Sun, X } from "lucide-react"
import { Button } from "@/components/ui/button"
import { Kbd, KbdGroup } from "@/components/ui/kbd"
import { Separator } from "@/components/ui/separator"
import { Slider } from "@/components/ui/slider"
import { Switch } from "@/components/ui/switch"
import { Tabs, TabsList, TabsTrigger } from "@/components/ui/tabs"
import { Tooltip, TooltipContent, TooltipProvider, TooltipTrigger } from "@/components/ui/tooltip"

type Item = { id: number; app: string; title: string; icon?: string; level: number }
type State = {
  windows: Item[]; paused: boolean; dark: boolean; settings: boolean; warning: string
  theme: string; wheel: string; keys: string; indicator: boolean; login: boolean; count: number
  wheelReady: boolean; keysReady: boolean
  ack?: number
}
type Command = { action: string; id?: number; value?: number; option?: string; seq?: number }
type Update = State | (Omit<State, "windows"> & { windows: null; levels: Record<number, number> })
type Bridge = {
  postMessage(command: Command): void
  addEventListener(type: "message", handler: (event: MessageEvent<Update>) => void): void
}
const bridge = (window as unknown as { chrome: { webview: Bridge } }).chrome.webview
function send(action: string, args?: Omit<Command, "action">) {
  bridge.postMessage({ action, ...args })
}

function Tip({ text, children }: { text: string; children: ReactElement }) {
  return <Tooltip><TooltipTrigger asChild>{children}</TooltipTrigger>
    <TooltipContent sideOffset={5} className="max-w-72 break-words">{text}</TooltipContent>
  </Tooltip>
}

function Tool({ label, action, children }: { label: string; action: string; children: ReactNode }) {
  return <Tip text={label}>
    <Button variant="ghost" size="icon-sm" className="text-muted-foreground hover:text-foreground"
      aria-label={label} onClick={() => send(action)}>{children}</Button>
  </Tip>
}

// One ordered WebView message stream. Keep only the newest edit for each live row.
let nextSeq = 0, lastAck = 0
const pending = new Map<number, { seq: number; clear: () => void }>()

const WindowControl = memo(function WindowControl({ item, paused }: { item: Item; paused: boolean }) {
  const [preview, setPreview] = useState<number | null>(null)
  const [failedIcon, setFailedIcon] = useState<string>()
  const level = preview ?? item.level
  function change(value: number) {
    const seq = ++nextSeq
    pending.set(item.id, { seq, clear: () => setPreview(null) })
    setPreview(value)
    send("level", { id: item.id, value, seq })
  }
  const identity = item.app + " — " + item.title
  return <li className="flex h-[76px] flex-col justify-center gap-1.5">
    <div className="flex items-center gap-2.5">
      {item.icon && item.icon !== failedIcon
        ? <img className="size-5 shrink-0" draggable="false" src={item.icon} alt="" onError={() => setFailedIcon(item.icon)} />
        : <AppWindow className="size-5" />}
      <span className="max-w-[42%] truncate text-[14px] font-medium tracking-[-0.018em]">{item.app}</span>
      <span className="min-w-0 flex-1 truncate text-[13px] text-muted-foreground" title={item.title}>{item.title}</span>
      <Tip text="Reset to original brightness (100%)">
        <Button variant="outline" size="xs" className="h-[25px] w-[55px] font-mono font-normal text-[12px] tabular-nums"
          aria-label={"Reset " + identity} disabled={paused}
          onClick={() => change(100)}>{level}%</Button>
      </Tip>
    </div>
    <Slider min={10} max={150} step={5} value={[level]} aria-label={identity} disabled={paused}
      data-original={level === 100 ? "true" : "false"}
      onValueChange={([value]) => change(value)} />
  </li>
})

function Keys({ state }: { state: State }) {
  const wheel = state.wheel !== "Off" && state.wheelReady !== false
  const mods = wheel ? state.wheel : state.keysReady === false ? "Off" : state.keys
  if (state.settings) return <span>Window Dimmer 0.1.4</span>
  if (state.paused) return <span>Dimming paused</span>
  if (mods === "Off") return <span>{state.count} adjusted</span>
  return <Tip text={wheel ? "Hold both keys and scroll over a window. Middle-click to reset." : "Adjust the active window. Press Home with the same keys to reset."}>
    <KbdGroup className="gap-1">
      {mods.split(" + ").map(key => <Kbd key={key} className="border px-1.5">{key}</Kbd>)}
      <span className="mx-0.5">+</span>
      {wheel ? <span className="flex gap-1 items-center"><Mouse className="size-3.5"/>Scroll</span> : "PgUp / PgDn"}
    </KbdGroup>
  </Tip>
}

const shortcuts = ["Alt + Shift", "Ctrl + Alt", "Ctrl + Shift", "Off"]
function Options({ title, hint, field, value, choices, icons }: {
  title: string; hint?: string; field: string; value: string; choices: string[]; icons?: ReactElement[]
}) {
  return <section>
    <h2 className="font-medium tracking-tight">{title}</h2>
    {hint && <p className="mt-1 text-[12px] leading-4 text-muted-foreground">{hint}</p>}
    <Tabs value={value} onValueChange={option => send(field, { option })} className="mt-2.5">
      <TabsList aria-label={title} className="w-full">
        {choices.map((option,i) => <TabsTrigger key={option} value={option} className="text-[12px] px-1">
          {icons?.[i]}{option}</TabsTrigger>)}
      </TabsList>
    </Tabs>
  </section>
}

function Preferences({ state }: { state: State }) {
  return <div className="space-y-5 p-5 text-[14px]">
    <Options title="Appearance" field="theme" value={state.theme} choices={["System","Light","Dark"]}
      icons={[<Monitor/>, <Sun/>, <Moon/>]} />
    <Options title="Mouse wheel" field="wheel" value={state.wheel} choices={shortcuts}
      hint="Hold the keys and scroll over a window. Middle-click to reset." />
    <Options title="Keyboard" field="keys" value={state.keys} choices={shortcuts}
      hint="Hold the keys and press PgUp or PgDn. Home resets the level." />
    <Separator />
    <label className="flex items-center justify-between text-[13px] font-medium">Show brightness indicator
      <Switch checked={state.indicator} aria-label="Show brightness indicator"
        onCheckedChange={v => send("indicator", {value: Number(v)})} /></label>
    <label className="flex items-center justify-between text-[13px] font-medium">Launch at sign-in
      <Switch checked={state.login} aria-label="Launch at sign-in"
        onCheckedChange={v => send("login", {value: Number(v)})} /></label>
  </div>
}

// The key handler outlives individual lists of window titles and icons.
function useEscapeAction(action: "back" | "hide") {
  useEffect(() => {
    const close = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !e.defaultPrevented) send(action)
    }
    window.addEventListener("keydown", close)
    return () => window.removeEventListener("keydown", close)
  }, [action])
}

function Panel({ state }: { state: State }) {
  useEscapeAction(state.settings ? "back" : "hide")
  return <TooltipProvider delayDuration={450}>
    <main className="flex h-dvh flex-col">
      <header className="flex h-[58px] shrink-0 items-center gap-1 border-b px-3.5">
        {state.settings ? <Tool label="Back" action="back"><ArrowLeft/></Tool>
          : <div className="flex items-center justify-center size-[25px] ml-1 mr-1.5 rounded-[7px] bg-foreground text-background">
              <Contrast className="size-[17px]" strokeWidth={2.1}/>
            </div>}
        <h1 onPointerDown={e => { if (e.button === 0) send("drag") }}
          className="flex h-full flex-1 items-center text-[16px] font-semibold tracking-[-0.035em]">
          {state.settings ? "Settings" : "Window Dimmer"}</h1>
        {!state.settings && <>
          <Tool label={state.paused ? "Resume dimming" : "Pause dimming"} action="pause">{state.paused ? <Play/> : <Pause/>}</Tool>
          <Tool label="Settings" action="settings"><Settings2/></Tool>
        </>}
        <Tool label="Hide to tray" action="hide"><X/></Tool>
      </header>
      {state.warning && <p role="alert" className="border-b p-3 text-xs text-destructive">{state.warning}</p>}
      <section key={state.settings ? "settings" : "windows"} className="min-h-0 flex-1 overflow-auto">
        {state.settings ? <Preferences state={state}/> : state.windows.length
        ? <ul className="px-5 py-2">{state.windows.map(item =>
          <WindowControl key={item.id} item={item} paused={state.paused}/>)}</ul>
        : <div className="flex h-full items-center justify-center text-sm text-muted-foreground">Open a window to adjust its brightness.</div>}
      </section>
      <footer className="flex h-[54px] shrink-0 items-center gap-1.5 border-t pl-5 pr-3.5 text-xs text-muted-foreground">
        <div className="flex-1"><Keys state={state}/></div>
        <Button variant="ghost" size="sm" disabled={!state.count && !state.paused} className="text-[13px]" onClick={() => send("reset")}>
          <RotateCcw className="size-3.5"/> Reset all</Button>
        <Separator orientation="vertical" className="data-[orientation=vertical]:h-4"/>
        <Tool label="Quit Window Dimmer" action="quit"><Power/></Tool>
      </footer>
    </main>
  </TooltipProvider>
}

const root = createRoot(document.getElementById("root")!)
let rows: Item[] = []
bridge.addEventListener("message", ({data}) => {
  const ack = data.ack ?? nextSeq // The synchronous test bridge omits ack.
  if (ack < lastAck) return
  lastAck = ack
  nextSeq = Math.max(nextSeq, ack)
  document.documentElement.classList.toggle("dark", data.dark)
  if (data.windows !== null) rows = data.windows
  else rows = rows.map(row => {
    const level = data.levels[row.id]
    return level == null || row.level === level ? row : { ...row, level }
  })
  root.render(<Panel state={{ ...data, windows: rows }}/>)
  // Retire the preview with the host render, including replies with no changed levels.
  for (const [id, edit] of pending) {
    if (edit.seq <= ack || data.paused || data.settings ||
        (data.windows !== null && !data.windows.some(row => row.id === id))) {
      pending.delete(id)
      edit.clear()
    }
  }
})
send("ready")
