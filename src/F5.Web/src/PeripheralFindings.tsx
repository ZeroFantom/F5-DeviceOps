export const peripheralLabels:Record<string,string>={'keyboard-input':'Нажатия клавиатуры (частичная проверка)','mouse-buttons':'Кнопки мыши (частичная проверка)','button-hold':'Удержание выбранной кнопки','wheel-up':'Колесо вверх','wheel-down':'Колесо вниз','pointer-movement':'Движение курсора по углам','audio-left':'Левый аудиоканал','audio-right':'Правый аудиоканал'};
export function PeripheralFindings({findings}:{findings?:{key:string;state:string}[]|null}){
 if(!findings?.length)return null;
 return <div><p>Покрытие теста: подтверждено наблюдение, не полная аппаратная исправность.</p>{findings.map(f=><p key={f.key}>{peripheralLabels[f.key]||f.key} · {f.state==='ok'?'Подтверждено':f.state==='attention'?'Требуется проверка':'Не подтверждено'}</p>)}</div>;
}
