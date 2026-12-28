import { BookOpen, Globe, Sprout, type LucideIcon } from 'lucide-react'

// Three colors for the glass, and the accent.
export type Colors = [string, string, string, string]
export type Card = { id: string; title: string; label?: [string, string]; module: string; due?: string; level: number; bug?: boolean }
export type NewTask = { id: string; title: string; module: string; level: number; priority: string; day: string }
export type Project = {
  name: string
  icon: LucideIcon
  colors: Colors
  // The sidebar has no color of its own.
  black?: true
  // As the board starts: four to do, three that agents hold, one that waits in Review.
  cards: Card[]
  // A module, and how many of its tasks were done before the ones on the board.
  modules: [string, number][]
  // What New task writes, one after the other.
  adds: NewTask[]
  brief: string
  // What each task says, then its steps.
  notes: Record<string, string[]>
  flow: Flow
}
// A diagram on the Design page: text and place of each step (a choice is a diamond),
// and what leads to what. The first three are there, and an agent draws the others.
export type Flow = { name: string; nodes: [text: string, x: number, y: number, choice?: true][]; edges: [from: number, to: number, label?: string][] }

const RED = '#F2665C'
const CYAN = '#4CC3D9'
const PINK = '#FF8FB1'
const ORANGE = '#F2A25C'
const GREEN = '#7FD08A'

// The projects behind the hero's board. The page takes the theme of the one in front.
export const PROJECTS: Project[] = [
  {
    name: 'Personal Website',
    icon: Globe,
    colors: ['#2F49F5', '#B25CFF', '#FF9466', '#A9B8FF'],
    black: true,
    cards: [
      { id: 'WEB-4', title: 'Fix the HTTPS redirect loop', label: ['Bug', RED], module: 'Launch', due: 'Dec 26', level: 3, bug: true },
      { id: 'WEB-5', title: 'Draft three case studies for the portfolio page', label: ['Content', CYAN], module: 'Portfolio', due: 'Jan 2', level: 2 },
      { id: 'WEB-6', title: 'Compress hero images', module: 'Launch', level: 1 },
      { id: 'WEB-11', title: 'Search across every post', label: ['Design', PINK], module: 'Blog', due: 'Jan 2', level: 3 },
      { id: 'WEB-7', title: 'Write the About page', label: ['Content', CYAN], module: 'Launch', due: 'Today', level: 3 },
      { id: 'WEB-17', title: 'Redesign the pricing table so the plans fit on a phone', label: ['Design', PINK], module: 'Launch', due: 'Dec 31', level: 3 },
      { id: 'WEB-12', title: 'Lazy-load images', label: ['Perf', ORANGE], module: 'Launch', due: 'Dec 30', level: 2 },
      { id: 'WEB-13', title: 'Write alt text for every image', label: ['Content', CYAN], module: 'Blog', due: 'Jan 5', level: 1 },
    ],
    modules: [['Launch', 7], ['Blog', 3], ['Portfolio', 0]],
    adds: [
      { id: 'WEB-31', title: 'Add a search page', module: 'Blog', level: 3, priority: 'High', day: 'Friday' },
      { id: 'WEB-32', title: 'Order the printed cards', module: 'Launch', level: 2, priority: 'Medium', day: 'Tomorrow' },
      { id: 'WEB-33', title: 'Check the site on a phone', module: 'Launch', level: 3, priority: 'High', day: 'Monday' },
    ],
    brief: 'A portfolio and blog for a product designer. Fast, calm, and easy to update.',
    notes: {
      'WEB-4': ['Old links bounce between http and https until the browser gives up.', 'Reproduce it with an old link', 'Keep one redirect rule', 'Test ten old links'],
      'WEB-5': ['Three projects, told as problem, work, and result.', 'Pick the three projects', 'Write a page for each', 'Ask for permission to show them'],
      'WEB-6': ['The home page loads 4 MB of pictures.', 'Export as WebP', 'Set sizes for phones', 'Compare before and after'],
      'WEB-11': ['A search field on the blog that looks in every post.', 'Build the index', 'Draw the results', 'Handle no results'],
      'WEB-7': ['Who I am and what I like to work on, in under 200 words.', 'Collect the facts', 'Write a first draft', 'Cut it to 200 words'],
      'WEB-17': ['The three plans read as one wall of text on a phone.', 'Audit what each plan includes', 'Stack the plans', 'Check it at 360 px'],
      'WEB-12': ['Pictures below the first screen can wait until they are needed.', 'Find the pictures below the fold', 'Load them late', 'Measure the page again'],
      'WEB-13': ['Every picture needs a text that says what it shows.', 'List the pictures', 'Write the texts', 'Read them with a screen reader'],
    },
    flow: {
      name: 'Site map',
      nodes: [['Home page', 40, 210], ['Case studies', 260, 90], ['About', 260, 210], ['Blog', 260, 330], ['Want to talk?', 480, 194, true], ['Contact form', 740, 120], ['Newsletter', 740, 300]],
      edges: [[0, 1], [0, 2], [0, 3], [2, 4], [4, 5, 'yes'], [4, 6, 'later']],
    },
  },
  {
    name: 'Allotment',
    icon: Sprout,
    colors: ['#0E8F6E', '#3FD0C9', '#E8F26B', '#8FE3B8'],
    cards: [
      { id: 'PLOT-3', title: 'Find a tap for the water butt', label: ['Repair', RED], module: 'Water', due: 'Dec 26', level: 3 },
      { id: 'PLOT-8', title: 'Plan the spring beds around the new greenhouse', label: ['Beds', GREEN], module: 'Spring', due: 'Jan 9', level: 2 },
      { id: 'PLOT-9', title: 'Price up seed potatoes', module: 'Spring', level: 1 },
      { id: 'PLOT-14', title: "Sum up last year's harvest", label: ['Notes', CYAN], module: 'Records', due: 'Jan 4', level: 2 },
      { id: 'PLOT-6', title: 'Compare seed suppliers', label: ['Seeds', ORANGE], module: 'Spring', due: 'Today', level: 3 },
      { id: 'PLOT-10', title: 'Turn the rainfall log into a watering plan', label: ['Notes', CYAN], module: 'Water', due: 'Jan 3', level: 3 },
      { id: 'PLOT-12', title: 'List the jobs for March', label: ['Beds', GREEN], module: 'Spring', due: 'Jan 6', level: 1 },
      { id: 'PLOT-5', title: 'Draft a letter about the fence', module: 'Records', due: 'Dec 30', level: 2 },
    ],
    modules: [['Spring', 2], ['Water', 5], ['Records', 1]],
    adds: [
      { id: 'PLOT-21', title: 'Book the wood chip', module: 'Spring', level: 2, priority: 'Medium', day: 'Friday' },
      { id: 'PLOT-22', title: 'Test the soil', module: 'Records', level: 3, priority: 'High', day: 'Sunday' },
    ],
    brief: 'One plot, four beds, and a greenhouse that arrives in spring.',
    notes: {
      'PLOT-3': ['The tap drips and the butt is empty by the weekend.', 'Measure the thread', 'Compare three taps', 'Note the best price'],
      'PLOT-8': ['The greenhouse takes the sunny corner, so two beds have to move.', 'Draw the plot to scale', 'Place the greenhouse', 'Move the beds'],
      'PLOT-9': ['Two early kinds and one late one, 3 kg each.', 'List the kinds', 'Compare prices', 'Write the order'],
      'PLOT-14': ['What grew well, what did not, and what to change.', 'Add up the weights', 'Compare with last year', 'Write half a page'],
      'PLOT-6': ['Price, delivery, and how fresh the seeds are.', 'List the suppliers', 'Compare prices', 'Recommend one'],
      'PLOT-10': ['A year of rain by week. When does each bed need water?', 'Read the log', 'Find the dry weeks', 'Write the plan'],
      'PLOT-12': ['Everything that has to happen before the first sowing.', "Look at last year's March", 'List the jobs', 'Put them in order'],
      'PLOT-5': ['A friendly letter to the committee about the broken fence.', 'Say what is broken', 'Suggest a fix', 'Keep it to one page'],
    },
    flow: {
      name: 'A bed through the year',
      nodes: [['Sow indoors', 40, 210], ['Harden off', 260, 210], ['Any frost left?', 480, 194, true], ['Wait a week', 480, 60], ['Plant out', 740, 210], ['Water and feed', 740, 330], ['Harvest', 480, 380]],
      edges: [[0, 1], [1, 2], [2, 3, 'yes'], [2, 4, 'no'], [4, 5], [5, 6]],
    },
  },
  {
    name: 'Zine',
    icon: BookOpen,
    colors: ['#C2456B', '#FF7A59', '#FFD36B', '#FFB86B'],
    cards: [
      { id: 'ZINE-9', title: 'Fix the page order', label: ['Print', RED], module: 'Issue 4', due: 'Dec 26', level: 3, bug: true },
      { id: 'ZINE-11', title: 'Write interview questions for the print shop', label: ['Words', CYAN], module: 'Issue 4', due: 'Jan 2', level: 3 },
      { id: 'ZINE-12', title: 'Resize the cover scans', label: ['Art', PINK], module: 'Issue 4', level: 1 },
      { id: 'ZINE-15', title: 'Proofread the letters page', label: ['Words', CYAN], module: 'Issue 4', due: 'Jan 5', level: 2 },
      { id: 'ZINE-7', title: 'Draft the centre spread', label: ['Art', PINK], module: 'Issue 4', due: 'Today', level: 3 },
      { id: 'ZINE-10', title: 'Compare paper prices for a run of two hundred', label: ['Print', RED], module: 'Printing', due: 'Dec 31', level: 2 },
      { id: 'ZINE-13', title: 'Index the past issues', module: 'Archive', due: 'Jan 8', level: 1 },
      { id: 'ZINE-6', title: "Write the editor's note", label: ['Words', CYAN], module: 'Issue 4', due: 'Dec 29', level: 2 },
    ],
    modules: [['Issue 4', 6], ['Printing', 1], ['Archive', 0]],
    adds: [
      { id: 'ZINE-18', title: 'Ask for cover art', module: 'Issue 4', level: 3, priority: 'High', day: 'Friday' },
      { id: 'ZINE-19', title: 'Book the stapler', module: 'Printing', level: 2, priority: 'Medium', day: 'Monday' },
    ],
    brief: 'Issue 4 is about small print shops. Two hundred copies, stapled by hand.',
    notes: {
      'ZINE-9': ['Pages 6 and 11 are swapped in the print file.', 'Check the page plan', 'Swap the pages', 'Fold a test copy'],
      'ZINE-11': ['Ten questions for the two people who run the shop.', 'Read their old interviews', 'Write the questions', 'Cut them to ten'],
      'ZINE-12': ['The scans are too large for the layout file.', 'Straighten the scans', 'Resize to 300 dpi', 'Replace them in the layout'],
      'ZINE-15': ['Four letters, one page.', 'Fix the typos', 'Check the names', 'Fit it on one page'],
      'ZINE-7': ['A map of every print shop in the city, across both pages.', 'Collect the addresses', 'Sketch the map', 'Leave room for the staples'],
      'ZINE-10': ['Recycled, 100 g, for 200 copies of 24 pages.', 'Ask three suppliers', 'Compare the prices', 'Recommend one'],
      'ZINE-13': ['Which article is in which issue, so readers can find it.', 'List the articles', 'Sort them by subject', 'Set the page'],
      'ZINE-6': ['Why this issue, in 150 words.', 'Read the whole issue', 'Write a draft', 'Cut it to 150 words'],
    },
    flow: {
      name: 'From pitch to print',
      nodes: [['Pitch', 40, 210], ['First draft', 260, 210], ['Ready to set?', 480, 194, true], ['Edit it', 370, 350], ['Layout', 740, 120], ['Test copy', 740, 240], ['Print run', 740, 360]],
      edges: [[0, 1], [1, 2], [2, 3, 'not yet'], [3, 1], [2, 4, 'yes'], [4, 5], [5, 6]],
    },
  },
]
