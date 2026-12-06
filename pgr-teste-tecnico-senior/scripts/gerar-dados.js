#!/usr/bin/env node
'use strict';

const fs = require('node:fs');
const path = require('node:path');

const seed = Number(process.env.SEED || process.argv[2] || 20261130);
let state = seed >>> 0;
const rand = () => {
  state = (1664525 * state + 1013904223) >>> 0;
  return state / 4294967296;
};
const int = (a, b) => Math.floor(rand() * (b - a + 1)) + a;
const pick = (arr) => arr[int(0, arr.length - 1)];
const pickWeighted = (pairs) => {
  const r = rand();
  let acc = 0;
  for (const [val, w] of pairs) {
    acc += w;
    if (r <= acc) return val;
  }
  return pairs[pairs.length - 1][0];
};
const esc = (v) => {
  const s = String(v ?? '');
  return /[",\n\r]/.test(s) ? '"' + s.replaceAll('"', '""') + '"' : s;
};

const out = path.resolve(__dirname, '../sql/dados');
fs.mkdirSync(out, { recursive: true });

function writeCsv(name, header, rows) {
  const lines = [header.join(',')];
  for (const r of rows) {
    lines.push(r.map(esc).join(','));
  }
  fs.writeFileSync(path.join(out, name), lines.join('\n') + '\n', 'utf8');
}

const DIAS_SEMANA = [
  'domingo',
  'segunda-feira',
  'terça-feira',
  'quarta-feira',
  'quinta-feira',
  'sexta-feira',
  'sábado',
];

const NOMES_PLANTAS = [
  ['Unidade Industrial Alfa', 'PL-01'],
  ['Unidade Industrial Beta', 'PL-02'],
  ['Unidade Industrial Gama', 'PL-03'],
  ['Unidade Industrial Delta', 'PL-04'],
  ['Unidade Industrial Épsilon', 'PL-05'],
  ['Unidade Industrial Zeta', 'PL-06'],
  ['Unidade Industrial Eta', 'PL-07'],
  ['Unidade Industrial Teta', 'PL-08'],
  ['Unidade Industrial Iota', 'PL-09'],
  ['Unidade Industrial Kappa', 'PL-10'],
  ['Unidade Industrial Lambda', 'PL-11'],
  ['Unidade Industrial Mi', 'PL-12'],
];

const plants = NOMES_PLANTAS.map(([nome, codigo], i) => [i + 1, nome, codigo, true]);
writeCsv('planta.csv', ['id', 'nome', 'codigo', 'ativa'], plants);

const CARGOS = [
  ['Operador de Linha', 0.40],
  ['Técnico de Processo', 0.22],
  ['Supervisor de Turno', 0.16],
  ['Coordenador de Área', 0.12],
  ['Gerente de Manufatura', 0.07],
  ['Diretor Industrial', 0.03],
];
const people = Array.from({ length: 180 }, (_, i) => [
  i + 1,
  `Colaborador Simulado ${String(i + 1).padStart(3, '0')}`,
  `colaborador${i + 1}@simulado.local`,
  pickWeighted(CARGOS),
  (i % 12) + 1,
]);
writeCsv('pessoa.csv', ['id', 'nome', 'email', 'cargo', 'planta_id'], people);

const pillars = [
  [1, 'Segurança', 1],
  [2, 'Qualidade', 2],
  [3, 'Entrega', 3],
  [4, 'Custo', 4],
  [5, 'Gente', 5],
  [6, 'Meio Ambiente', 6],
];
writeCsv('pilar.csv', ['id', 'descricao', 'ordem'], pillars);

const inds = [
  [1, 'Delay', '%', 8.0, 4.0, 8.0],
  [2, 'Speed Loss', '%', 10.0, 5.0, 10.0],
  [3, 'Waste', '%', 5.0, 2.5, 5.0],
  [4, 'OEE', '%', 85.0, 85.0, 75.0],
];
writeCsv('indicador.csv', ['id', 'nome', 'unidade', 'meta', 'limite_verde', 'limite_amarelo'], inds);

// Gera calendário de 365 dias com maior peso em dias úteis
const allDates = [];
const workDates = [];
for (let i = 0; i < 365; i++) {
  const d = new Date(Date.UTC(2026, 0, 1 + i));
  const iso = d.toISOString().slice(0, 10);
  const dow = d.getUTCDay();
  const entry = { iso, diaSemana: DIAS_SEMANA[dow], isWorkday: dow >= 1 && dow <= 5 };
  allDates.push(entry);
  if (entry.isWorkday) workDates.push(entry);
}
const pickDate = () => (rand() < 0.85 ? pick(workDates) : pick(allDates));

const TURNOS = [
  ['07:00:00', '07:45:00'],
  ['15:00:00', '15:45:00'],
  ['23:00:00', '23:40:00'],
];
const NIVEIS = [
  ['N1', 0.45],
  ['N2', 0.25],
  ['N3', 0.15],
  ['N4', 0.10],
  ['N5', 0.05],
];
const STATUS_REUNIAO = [
  ['CONCLUIDA', 0.82],
  ['EM_ANDAMENTO', 0.08],
  ['AGENDADA', 0.06],
  ['CANCELADA', 0.04],
];

const meetings = [];
for (let i = 1; i <= 20000; i++) {
  const dt = pickDate();
  const turno = pick(TURNOS);
  const nivel = pickWeighted(NIVEIS);
  const status = pickWeighted(STATUS_REUNIAO);
  const plantaId = int(1, 12);
  meetings.push([
    i,
    plantaId,
    nivel,
    dt.iso,
    dt.diaSemana,
    `${dt.iso} ${turno[0]}`,
    `${dt.iso} ${turno[1]}`,
    status,
    int(600, 2700),
    `Síntese da reunião ${nivel} da unidade ${plantaId} em ${dt.iso} com revisão de KPIs e tratativas de rotina.`,
  ]);
}
writeCsv(
  'reuniao.csv',
  ['id', 'planta_id', 'nivel', 'data_reuniao', 'dia_semana', 'inicio', 'fim', 'status', 'campo_timer_segundos', 'resumo_texto'],
  meetings
);

// Presença vinculada prioritariamente a colaboradores da mesma planta
const peopleByPlant = new Map();
for (const p of people) {
  const arr = peopleByPlant.get(p[4]) || [];
  arr.push(p[0]);
  peopleByPlant.set(p[4], arr);
}

const attendance = [];
for (const m of meetings) {
  const pool = peopleByPlant.get(m[1]);
  const chosen = new Set();
  for (let j = 0; j < 4; j++) {
    let pid = pool[(m[0] * 3 + j * 5) % pool.length];
    while (chosen.has(pid)) pid = (pid % 180) + 1;
    chosen.add(pid);
    const papel = j === 0 ? 'Facilitador' : j === 1 ? 'Secretário' : pick(['Participante', 'Especialista']);
    attendance.push([m[0], pid, rand() > 0.14, papel]);
  }
}
writeCsv('reuniao_usuario.csv', ['reuniao_id', 'pessoa_id', 'presente', 'papel'], attendance);

const rp = [];
for (const m of meetings) {
  for (let p = 1; p <= 6; p++) {
    rp.push([m[0], p, int(45, 420), `Pauta ${pillars[p - 1][1]} revisada na reunião ${m[0]} (${m[2]}).`]);
  }
}
writeCsv('reuniao_pilar.csv', ['reuniao_id', 'pilar_id', 'timer_segundos', 'observacao'], rp);

// Medições de indicadores (faixas realistas por KPI, overrides e acumulados)
function sampleKpi(indId) {
  if (indId === 1) return Number((0.5 + rand() * 13.5).toFixed(2)); // Delay %
  if (indId === 2) return Number((1.0 + rand() * 15.0).toFixed(2)); // Speed Loss %
  if (indId === 3) return Number((0.2 + rand() * 8.3).toFixed(2));  // Waste %
  return Number((58.0 + rand() * 36.0).toFixed(2));                 // OEE %
}

const TIPOS_PERIODO = [
  ['DIA', 0.65],
  ['MES', 0.20],
  ['TRIMESTRE', 0.10],
  ['ANO', 0.05],
];

const vals = [];
const metas = [];
const snaps = [];
for (let i = 0; i < 64000; i++) {
  const m = meetings[i % meetings.length];
  const ind = (i % 4) + 1;
  const real = sampleKpi(ind);
  const acumulado = Number((real * (0.92 + rand() * 0.16)).toFixed(2));
  const hasOverride = rand() < 0.08;
  const overrideVal = hasOverride ? String(sampleKpi(ind)) : '';
  const origem = hasOverride ? 'OVERRIDE_MANUAL' : pickWeighted([['TELEMETRIA', 0.78], ['SISTEMA', 0.22]]);
  const payload = hasOverride
    ? JSON.stringify({ justificativa: 'Ajuste de contingência após falha de telemetria', valor_original: real, seed })
    : JSON.stringify({ fonte: origem, turno: m[5].slice(11, 16), seed });

  vals.push([i + 1, m[1], m[0], ind, m[3], real, acumulado, overrideVal, origem, payload]);
  metas.push([i + 1, m[1], ind, m[3], String(inds[ind - 1][3]), pickWeighted(TIPOS_PERIODO)]);

  if (i < 12000) {
    const dVal = sampleKpi(1);
    const sVal = sampleKpi(2);
    const wVal = sampleKpi(3);
    const oVal = sampleKpi(4);
    snaps.push([
      i + 1,
      m[1],
      m[3],
      dVal,
      sVal,
      wVal,
      oVal,
      JSON.stringify({ delay: dVal, speed_loss: sVal, waste: wVal, oee: oVal, tendencia: pick(['MELHORA', 'ESTAVEL', 'QUEDA']) }),
      rand() < 0.15,
    ]);
  }
}
writeCsv(
  'indicador_valor.csv',
  ['id', 'planta_id', 'reuniao_id', 'indicador_id', 'periodo', 'real', 'acumulado', 'override_valor', 'origem', 'payload'],
  vals
);
writeCsv('meta_indicador.csv', ['id', 'planta_id', 'indicador_id', 'periodo', 'valor', 'tipo_periodo'], metas);
writeCsv(
  'dashboard_snapshot.csv',
  ['id', 'planta_id', 'periodo', 'delay', 'speed_loss', 'waste', 'oee', 'kpi_json', 'recalculado'],
  snaps
);

const STATUS_PLANO = [
  ['EM_ANDAMENTO', 0.42],
  ['CONCLUIDO', 0.33],
  ['NAO_INICIADO', 0.18],
  ['CANCELADO', 0.07],
];
const plans = [];
for (let i = 1; i <= 18000; i++) {
  const m = meetings[i % meetings.length];
  const status = pickWeighted(STATUS_PLANO);
  const concluido = status === 'CONCLUIDO';
  const semaforo = concluido ? 'VERDE' : pickWeighted([['VERDE', 0.45], ['AMARELO', 0.30], ['VERMELHO', 0.25]]);
  const pool = peopleByPlant.get(m[1]);
  const donoId = pool[i % pool.length];
  plans.push([
    i,
    m[0],
    m[1],
    donoId,
    `Contramedida estruturada ${i} definida na reunião ${m[0]} (${m[2]}) para estabilização operacional.`,
    pick(allDates).iso,
    status,
    semaforo,
    concluido,
  ]);
}
writeCsv(
  'plano_acao.csv',
  ['id', 'reuniao_id', 'planta_id', 'dono_id', 'descricao', 'prazo', 'status', 'semaforo', 'concluido'],
  plans
);

const STATUS_PIAP = [
  ['ABERTO', 0.35],
  ['EM_ANALISE', 0.20],
  ['EM_TRATATIVA', 0.25],
  ['CONCLUIDO', 0.20],
];
const piaps = [];
const escs = [];
let escId = 1;
for (let i = 1; i <= 8000; i++) {
  const m = meetings[i % meetings.length];
  const pool = peopleByPlant.get(m[1]);
  const criadoPor = pool[(i * 5) % pool.length];
  piaps.push([
    i,
    m[1],
    m[0],
    criadoPor,
    `Desvio operacional #${i} identificado na unidade ${m[1]} durante ritual ${m[2]}`,
    `Impacto estimado de ${Number((1 + rand() * 18).toFixed(1))}% em perda de ritmo/qualidade`,
    `Contenção imediata aplicada pela equipe de turno para anomalia #${i}`,
    rand() < 0.30,
    rand() < 0.25,
    rand() < 0.35,
    pickWeighted(STATUS_PIAP),
    `${m[3]} 08:15:00`,
  ]);

  // Cadeia real de escalonamento N1 -> N2 -> N3 (-> N4 -> N5) com campo_escalonado_id coerente
  const hops = pickWeighted([[1, 0.55], [2, 0.30], [3, 0.10], [4, 0.05]]);
  const startLvl = Math.min(int(1, 4), 5 - hops);
  let prevEscId = '';
  for (let h = 0; h < hops; h++) {
    const origem = `N${startLvl + h}`;
    const destino = `N${startLvl + h + 1}`;
    const hora = String(9 + h * 2).padStart(2, '0');
    escs.push([
      escId,
      i,
      origem,
      destino,
      prevEscId,
      `Subida ${origem}->${destino} do PIAP #${i} por necessidade de recurso/decisão no nível superior.`,
      `${m[3]} ${hora}:00:00`,
    ]);
    prevEscId = escId;
    escId++;
  }
}
writeCsv(
  'piap.csv',
  ['id', 'planta_id', 'reuniao_id', 'criado_por', 'problema', 'impacto', 'acao_imediata', 'top3', 'go_and_see', 'suporte_solicitado', 'status', 'criado_em'],
  piaps
);
writeCsv(
  'escalonamento.csv',
  ['id', 'piap_id', 'nivel_origem', 'nivel_destino', 'campo_escalonado_id', 'motivo', 'criado_em'],
  escs
);

// Comentários polimórficos com entidade_id sempre coerente com o total real da entidade
const comments = [];
for (let i = 1; i <= 25000; i++) {
  const tipo = pickWeighted([['REUNIAO', 0.45], ['PIAP', 0.30], ['PLANO', 0.25]]);
  const entId = tipo === 'REUNIAO' ? int(1, meetings.length) : tipo === 'PIAP' ? int(1, piaps.length) : int(1, plans.length);
  comments.push([
    i,
    tipo,
    entId,
    int(1, people.length),
    `Registro de acompanhamento #${i} referente a ${tipo} ${entId}, com status operacional e próximo passo acordado.`,
    `${pick(allDates).iso} 12:30:00`,
  ]);
}
writeCsv('comentario.csv', ['id', 'entidade_tipo', 'entidade_id', 'pessoa_id', 'texto', 'criado_em'], comments);

const files = fs.readdirSync(out).sort();
const totalBytes = files.reduce((n, f) => n + fs.statSync(path.join(out, f)).size, 0);
console.log(`seed=${seed} arquivos=${files.length} bytes=${totalBytes}`);
