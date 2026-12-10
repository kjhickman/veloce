use bullet::{
    game::outputs::MaterialCount,
    nn::{
        InitSettings, Shape,
        optimiser::{AdamW, AdamWParams},
    },
    trainer::{
        save::SavedFormat,
        schedule::{TrainingSchedule, TrainingSteps, lr, wdl},
        settings::LocalSettings,
    },
    value::{ValueTrainerBuilder, loader::DirectSequentialDataLoader},
};

use crate::net::{
    CHESS768_COUNT, INPUT_BUCKETS, INPUT_COUNT, OUTPUT_BUCKETS, QA, QB, SCALE, inputs,
};

const CHECKPOINT_DIRECTORY: &str = "artifacts/nnue/checkpoints";

pub fn run(data: &str, id: &str, hidden: usize, superbatches: usize, lr_step: usize, wdl: f32) {
    let mut trainer = ValueTrainerBuilder::default()
        .dual_perspective()
        .optimiser(AdamW)
        .inputs(inputs())
        .output_buckets(MaterialCount::<OUTPUT_BUCKETS>)
        .save_format(&[
            SavedFormat::id("l0w")
                .transform(|store, weights| {
                    let factoriser = store.get("l0f").values.f32().repeat(INPUT_BUCKETS);
                    weights
                        .into_iter()
                        .zip(factoriser)
                        .map(|(a, b)| a + b)
                        .collect()
                })
                .round()
                .quantise::<i16>(QA),
            SavedFormat::id("l0b").round().quantise::<i16>(QA),
            SavedFormat::id("l1w")
                .round()
                .quantise::<i16>(QB)
                .transpose(),
            SavedFormat::id("l1b").round().quantise::<i16>(QA * QB),
        ])
        .loss_fn(|output, target| output.sigmoid().squared_error(target))
        .build(|builder, stm_inputs, ntm_inputs, output_buckets| {
            let l0f = builder.new_weights(
                "l0f",
                Shape::new(hidden, CHESS768_COUNT),
                InitSettings::Zeroed,
            );
            let mut l0 = builder.new_affine("l0", INPUT_COUNT, hidden);
            l0.weights = l0.weights + l0f.repeat(INPUT_BUCKETS);
            let l1 = builder.new_affine("l1", 2 * hidden, OUTPUT_BUCKETS);
            let stm_hidden = l0.forward(stm_inputs).screlu();
            let ntm_hidden = l0.forward(ntm_inputs).screlu();
            l1.forward(stm_hidden.concat(ntm_hidden))
                .select(output_buckets)
        });

    let stricter_clipping = AdamWParams {
        max_weight: 0.99,
        min_weight: -0.99,
        ..Default::default()
    };
    trainer
        .optimiser
        .set_params_for_weight("l0w", stricter_clipping);
    trainer
        .optimiser
        .set_params_for_weight("l0f", stricter_clipping);

    let schedule = TrainingSchedule {
        net_id: id.to_string(),
        eval_scale: SCALE as f32,
        steps: TrainingSteps {
            batch_size: 16_384,
            batches_per_superbatch: 6104,
            start_superbatch: 1,
            end_superbatch: superbatches,
        },
        wdl_scheduler: wdl::ConstantWDL { value: wdl },
        lr_scheduler: lr::StepLR {
            start: 0.001,
            gamma: 0.1,
            step: lr_step,
        },
        save_rate: 10,
    };

    std::fs::create_dir_all(CHECKPOINT_DIRECTORY).expect("create checkpoint directory");
    let settings = LocalSettings {
        threads: 4,
        test_set: None,
        output_directory: CHECKPOINT_DIRECTORY,
        batch_queue_size: 64,
    };

    trainer.run(
        &schedule,
        &settings,
        &DirectSequentialDataLoader::new(&[data]),
    );
}
